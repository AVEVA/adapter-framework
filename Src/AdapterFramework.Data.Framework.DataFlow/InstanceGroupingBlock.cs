// Copyright 2018-2026 AVEVA Group Limited
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//    http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.
// SPDX-License-Identifier: Apache-2.0
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Dataflow;
using Microsoft.Extensions.Logging;
using AdapterFramework.Data.DataModel;
using AdapterFramework.Data.Framework.Abstractions.MessageProcessing.Awaitable;
using AdapterFramework.Data.Framework.Abstractions.Messages;
using AdapterFramework.Data.Framework.Extensions;
using AdapterFramework.Data.Framework.Messages;
using AdapterFramework.Data.Framework.Messages.Awaitable;

namespace AdapterFramework.Data.Framework.DataFlow;

/// <summary>
/// Provides a dataFlow block that will group every data element received by <see cref="DataMessage"/>'s Id.
/// </summary>
public sealed class InstanceGroupingBlock : BaseBlock<Message>
{
    #region Private Constants

    private const int MinBatchCount = 1;
    private const int MinFlushTime = 15;
    private const string OutOfRangeExceptionTemplate = "Parameter must be at least {0}.";
    private const string ObsoleteCallbackOverload = "The callback now receives a FlushThenForwardMessage that must be posted to a definitions block, otherwise this block faults. Use the constructor that takes a DefinitionsBlock.";
    private const int DefaultListCapacity = 5;

    #endregion

    #region Private Fields

    // All instance output must leave through _flush: it routes every batch through the schema block.
    private readonly Action<Message> _flush;
    private readonly Timer _flushTimer;
    private readonly int _maxFlushTime;
    private readonly Dictionary<string, List<object>> _dynamicMessages;
    private readonly Dictionary<PartitionKey, Dictionary<string, List<object>>> _dynamicMessagesWithPartitionKey;
    private readonly BatchCounter _batch;
    private List<Link> _relationships;    
    private int _totalStreamingDataCount;    
    private List<StaticStreamData> _staticMessages;    
    private List<EventMessage> _eventMessages;    
    private MessageAction _messageAction;
    private int _lastFlush;
    private ScopeSidecarBuilder _sidecar;
    private List<ScopeSealBarrier> _awaitingFlush;

    #endregion

    #region Public Constructor

    /// <summary>
    /// Initializes a new instance of the <see cref="InstanceGroupingBlock"/> class that routes every batch through
    /// <paramref name="definitions"/> so that schemas are always flushed before the instances that use them.
    /// </summary>
    /// <param name="logger"><see cref="ILogger"/> instance.</param>
    /// <param name="capacity"> The max number of messages that may be buffered by the block. Use <see cref="DataflowBlockOptions"/> unbounded capacity.</param>
    /// <param name="flush">The terminal action for each batch, invoked by the definitions block's thread after it has flushed.</param>
    /// <param name="definitions">The block that owns schema definitions, normally a <see cref="SchemaGroupingBlock"/>.</param>
    /// <param name="maxBatchCount">The max number of messages to batch before flushing.</param>
    /// <param name="maxFlushTime">The max time in milliseconds before batched messages get flushed.</param>
    /// <param name="token">A cancellation token to observe while waiting for the task to complete.</param>
    /// <remarks>
    /// See <see cref="DefinitionsBlock"/> for the ordering, ownership and fail-stop rules. Dispose this block before <paramref name="definitions"/>.
    /// </remarks>
    public InstanceGroupingBlock(
           ILogger logger,
           int capacity,
           Action<Message> flush,
           DefinitionsBlock definitions,
           int maxBatchCount,
           int maxFlushTime,
           CancellationToken token)
           : this(BaseBlockExtensions.PostTo(definitions), logger, capacity, flush, maxBatchCount, maxFlushTime, token)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="InstanceGroupingBlock"/> class.
    /// </summary>
    /// <param name="logger"><see cref="ILogger"/> instance.</param>
    /// <param name="capacity"> The max number of messages that may be buffered by the block. Use <see cref="DataflowBlockOptions"/> unbounded capacity.</param>
    /// <param name="flush">The terminal action for each batch, invoked by the schema block's thread after it has flushed.</param>
    /// <param name="flushTypesStreams">The action that posts a <see cref="FlushThenForwardMessage"/> to the block that owns definitions, normally a <see cref="SchemaGroupingBlock"/>.</param>
    /// <param name="maxBatchCount">The max number of messages to batch before flushing.</param>
    /// <param name="maxFlushTime">The max time in milliseconds before batched messages get flushed.</param>
    /// <param name="token">A cancellation token to observe while waiting for the task to complete.</param>
    /// <remarks>
    /// Breaking behaviour change: this callback used to receive a force-flush <see cref="CommandMessage"/> that it could ignore.
    /// It now receives a <see cref="FlushThenForwardMessage"/> carrying the batch, which must be posted to the definitions block
    /// (for example <c>message => schema.PostOrThrow(message)</c>). A callback that ignores, rejects or misroutes it
    /// faults this block on the first flush and stops all data. See <see cref="DefinitionsBlock"/> for the full rules.
    /// </remarks>
    [Obsolete(ObsoleteCallbackOverload)]
    public InstanceGroupingBlock(
           ILogger logger,
           int capacity,
           Action<Message> flush,
           Action<Message> flushTypesStreams,
           int maxBatchCount,
           int maxFlushTime,
           CancellationToken token)
           : this(flushTypesStreams ?? throw new ArgumentNullException(nameof(flushTypesStreams)), logger, capacity, flush, maxBatchCount, maxFlushTime, token)
    {
    }

    #endregion

    #region Private Constructor

    private InstanceGroupingBlock(
           Action<Message> postDefinitions,
           ILogger logger,
           int capacity,
           Action<Message> flush,
           int maxBatchCount,
           int maxFlushTime,
           CancellationToken token)
           : base(logger, capacity, false, false, token)
    {
        ThrowHelper.ThrowIfArgumentNull(flush, nameof(flush));
        ThrowHelper.ThrowIfArgumentNull(postDefinitions, nameof(postDefinitions));

        if (maxBatchCount < MinBatchCount)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBatchCount), string.Format(CultureInfo.InvariantCulture, OutOfRangeExceptionTemplate, MinBatchCount));
        }

        _batch = new BatchCounter(maxBatchCount, logger);

        if (maxFlushTime < MinFlushTime)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFlushTime), string.Format(CultureInfo.InvariantCulture, OutOfRangeExceptionTemplate, MinFlushTime));
        }

        _flush = message => BaseBlockExtensions.PostForOrderedFlush(message, postDefinitions, flush);
        _maxFlushTime = maxFlushTime;

        _dynamicMessages = new Dictionary<string, List<object>>(maxBatchCount / 4);
        _dynamicMessagesWithPartitionKey = new(maxBatchCount / 4);
        _lastFlush = Environment.TickCount;
        _flushTimer = new Timer(HandleTimer, null, maxFlushTime, maxFlushTime);
    }

    #endregion

    private static readonly Action<ILogger, int, int, Exception> _batchSizeChanged =
    LoggerMessage.Define<int, int>(
        LogLevel.Debug,
        new EventId(DataflowEventIds.BatchSizeChanged, nameof(LogBatchSizeChanged)),
        "Data batch size change. Previous = {PreviousBatchCount}. New size = {NewBatchCount}.");

    public static void LogBatchSizeChanged(ILogger logger, int previousBatchCount, int newBatchCount)
    {
        if (logger != null)
        {
            _batchSizeChanged(logger, previousBatchCount, newBatchCount, null);
        }
    }

    #region Public Methods

    /// <inheritdoc/>
    /// <remarks>A <see cref="StateMessage"/> changes the batch size immediately, ahead of messages that are already queued.</remarks>
    public override bool Post(Message message)
    {
        _batch.ApplyBatchSize(message);
        return base.Post(message);
    }

    /// <inheritdoc/>
    /// <remarks>A <see cref="StateMessage"/> changes the batch size immediately, ahead of messages that are already queued.</remarks>
    public override Task<bool> PostAsync(Message message)
    {
        _batch.ApplyBatchSize(message);
        return base.PostAsync(message);
    }

    #endregion

    #region Protected Methods

    /// <inheritdoc/>
    protected override void Handle(Message message)
    {
        switch (message)
        {
            case RangeDeleteMessage rangeDelete:
                // A delete is an ordering boundary, even when the previous batch also deletes values.
                Flush(_messageAction);
                _flush(rangeDelete);
                break;
            case CommandMessage command:
                ProcessCommand(command);
                break;
            case EventMessage eventMessage:
                SetMessageActionAndFlushOnChange(eventMessage.MessageAction);
                ProcessData(eventMessage);
                break;
            case RelationshipMessage relationship:
                SetMessageActionAndFlushOnChange(relationship.MessageAction);
                ProcessRelationship(relationship);
                break;
            case StaticDataMessage staticData:
                SetMessageActionAndFlushOnChange(staticData.MessageAction);
                ProcessStaticData(staticData);
                break;
            case DataMessage data:
                SetMessageActionAndFlushOnChange(data.MessageAction);
                ProcessData(data);
                break;
            case BulkDataMessage bulkedData:
                SetMessageActionAndFlushOnChange(bulkedData.MessageAction);
                ProcessBulkedData(bulkedData);
                break;
            case StateMessage:
                ProcessState();
                break;
            case ScopeSealBarrier seal:
                ProcessSeal(seal);
                break;
            case FlushThenForwardMessage envelope:
                envelope.ReleaseMisrouted(Logger);
                break;
        }
    }

    /// <inheritdoc/>
    protected override Task HandleAsync(Message message)
    {
        throw new NotImplementedException();
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (Disposed || !disposing)
        {
            return;
        }

        _flushTimer.Dispose();

        DrainAndFlush(() => Flush(_messageAction));

        base.Dispose(true);
    }

    #endregion

    #region Private Methods

    private void HandleTimer(object state)
    {
        if (FlushDue())
        {
            MessageHandler.Post(new CommandMessage(false));
        }
    }

    private void ProcessCommand(CommandMessage command)
    {
        if (!command.ForceFlush && !FlushDue())
        {
            return;
        }

        Flush(_messageAction);
    }

    private void ProcessSeal(ScopeSealBarrier seal)
    {
        if (_sidecar?.Contains(seal.Scope) != true)
        {
            _flush(new ScopeMaterializationBarrier(seal.Scope, seal.ExpectedBarrierCount));
            return;
        }

        (_awaitingFlush ??= []).Add(seal);
        if (seal.FlushOnSeal)
        {
            Flush(_messageAction);
        }
    }

    private ScopeSidecarBuilder Track(ScopeToken scope)
    {
        if (scope is not null)
        {
            _sidecar ??= new ScopeSidecarBuilder();
        }

        return _sidecar;
    }

    private void ProcessRelationship(RelationshipMessage relationship)
    {   
        _relationships ??= new List<Link>(DefaultListCapacity);
        Track(relationship.Scope)?.AddEntry(ScopeSidecarKind.Relationships, _relationships.Count, relationship.Scope);
        _relationships.Add(relationship.Relationship);
        _batch.Add(null, 1);

        if (_batch.IsFull(null))
        {
            Flush(_messageAction);
        }
    }

    private void ProcessData(DataMessage data)
    {
        ProcessIncomingData(data);

        if (_batch.IsFull(data.PartitionKey))
        {
            Flush(_messageAction);
        }
    }

    private void ProcessData(EventMessage eventMessage)
    {
        _eventMessages ??= new List<EventMessage>(DefaultListCapacity);
        var sidecar = Track(eventMessage.Scope);

        if (eventMessage.Relationships != null) 
        {
            _relationships ??= new List<Link>(DefaultListCapacity);
            sidecar?.AddEntries(ScopeSidecarKind.Relationships, _relationships.Count, eventMessage.Relationships.Count, eventMessage.Scope);
            _relationships.AddRange(eventMessage.Relationships);
            eventMessage.Relationships = null;
        }

        sidecar?.AddEntry(ScopeSidecarKind.Events, _eventMessages.Count, eventMessage.Scope);
        _eventMessages.Add(eventMessage);

        _batch.Add(null, 1);

        if (_batch.IsFull(null))
        {
            Flush(_messageAction);
        }
    }

    private void ProcessStaticData(StaticDataMessage staticData)
    {
        _staticMessages ??= new List<StaticStreamData>(DefaultListCapacity);
        var sidecar = Track(staticData.Scope);
        if (staticData.Relationships != null)
        {
            _relationships ??= new List<Link>(DefaultListCapacity);
            sidecar?.AddEntries(ScopeSidecarKind.Relationships, _relationships.Count, staticData.Relationships.Count, staticData.Scope);
            _relationships.AddRange(staticData.Relationships);
        }

        sidecar?.AddEntry(ScopeSidecarKind.Entities, _staticMessages.Count, staticData.Scope);
        _staticMessages.Add(new StaticStreamData
        {
            Id = staticData.Id,
            InstanceId = staticData.InstanceId,
            Name = staticData.Name,
            Description = staticData.Description,
            DataSource = staticData.DataSource,
            Properties = staticData.ExtendedPropertiesDefinition,
            PropertyOverrides = staticData.PropertyOverrides,
            Value = staticData.Instance,
            Tags = staticData.Tags,
            Metadata = staticData.Metadata,
        });

        _batch.Add(null, 1);

        if (_batch.IsFull(null))
        {
            Flush(_messageAction);
        }
    }

    private void ProcessBulkedData(BulkDataMessage bulkedData)
    {
        if (_batch.IsOverLimit(bulkedData.PartitionKey, bulkedData.Instances.Count))
        {
            ProcessIncomingDataBulkInChunks(bulkedData);
        }
        else
        {
            AddBulkedValues(bulkedData);
            if (_batch.IsFull(bulkedData.PartitionKey))
            {
                Flush(_messageAction);
            }
        }
    }

    // The new size was applied when the state message was posted; this only flushes a batch that is already full.
    private void ProcessState()
    {
        if (_batch.AnyFull)
        {
            Flush(_messageAction);
        }
    }

    private void SetMessageActionAndFlushOnChange(MessageAction messageAction)
    {
        if (messageAction != _messageAction)
        {
            Flush(_messageAction);
            _messageAction = messageAction;
        }
    }

    private void Flush(MessageAction messageAction)
    {
        FlushBuffered(messageAction);
        _sidecar = null;

        if (_awaitingFlush is null)
        {
            return;
        }

        foreach (var seal in _awaitingFlush)
        {
            _flush(new ScopeMaterializationBarrier(seal.Scope, seal.ExpectedBarrierCount));
        }

        _awaitingFlush = null;
    }

    private void FlushBuffered(MessageAction messageAction)
    {
        if (_batch.Count == 0)
        {
            return;
        }

        var streamingDataArray = Array.Empty<StreamingDataInstance>();        
        var entitiesArray = Array.Empty<StaticStreamData>();
        var relationshipsArray = Array.Empty<Link>();
        var eventsArray = Array.Empty<Event>();

        var streamingDataCount = _dynamicMessages.Count;        
        var entitiesCount = _staticMessages?.Count ?? 0;
        var eventsCount = _eventMessages?.Count ?? 0;
        var linkCount = _relationships?.Count ?? 0;
                
        if (_dynamicMessagesWithPartitionKey.Count > 0)
        {
            foreach ((PartitionKey partitionKey, Dictionary<string, List<object>> dictionary) in _dynamicMessagesWithPartitionKey)
            {
                var streamingDataObjectCount = dictionary.Count;
                var streamingDataArrayWithPartitionKey = ArrayPool<StreamingDataInstance>.Shared.Rent(streamingDataObjectCount);

                var streamingDataTotalCount = 0;
                var index = 0;

                foreach ((string id, List<object> values) in dictionary)
                {
                    streamingDataArrayWithPartitionKey[index++] = new StreamingDataInstance
                    {
                        Id = id,
                        Values = values,
                    };

                    streamingDataTotalCount += values.Count;
                }

#pragma warning disable CA2000 // Dispose objects before losing scope
                var instanceMessageWithPartitionKey = new InstanceMessage(
                    streamingDataArrayWithPartitionKey,
                    entities: null,
                    events: null,
                    relationships: null,
                    streamingDataObjectCount,
                    streamingDataTotalCount,
                    entitiesCount: 0,
                    eventsCount: 0,
                    relationshipCount: 0,
                    messageAction,
                    true,
                    partitionKey)
                {
                    Sidecar = _sidecar?.BuildInstance(partitionKey, dictionary.Keys),
                };
#pragma warning restore CA2000 // Dispose objects before losing scope

                _flush(instanceMessageWithPartitionKey);
                _lastFlush = Environment.TickCount;
            }

            _dynamicMessagesWithPartitionKey.Clear();
            _batch.ClearPartitions();

            if (_batch.Count == 0)
            {
                return;
            }
        }

        if (streamingDataCount > 0)
        {
            streamingDataArray = ArrayPool<StreamingDataInstance>.Shared.Rent(streamingDataCount);            
            var index = 0;
            foreach (var item in _dynamicMessages)
            {
                streamingDataArray[index++] = new StreamingDataInstance
                {
                    Id = item.Key,
                    Values = item.Value,
                };
            }
        }

        if (entitiesCount > 0)
        {
            entitiesArray = ArrayPool<StaticStreamData>.Shared.Rent(entitiesCount);
            _staticMessages.CopyTo(entitiesArray);
        }

        if (linkCount > 0)
        {
            relationshipsArray = ArrayPool<Link>.Shared.Rent(linkCount);
            _relationships.CopyTo(relationshipsArray);
        }

        if (eventsCount > 0)
        {
            eventsArray = ArrayPool<Event>.Shared.Rent(eventsCount);
            for (var i = 0; i < eventsCount; i++)
            {
                var eventInstance = new Event()
                {
                    Id = _eventMessages[i].InstanceId,
                    TypeId = _eventMessages[i].Id,
                    Name = _eventMessages[i].Name,
                    Description = _eventMessages[i].Description,
                    StartTime = _eventMessages[i].StartTime,
                    EndTime = _eventMessages[i].EndTime,
                    DataSource = _eventMessages[i].DataSource,
                    Tags = _eventMessages[i].Tags,
                    Properties = _eventMessages[i].ExtendedPropertiesDefinition,
                    PropertyOverrides = _eventMessages[i].PropertyOverrides,
                    Metadata = _eventMessages[i].Metadata,
                    Value = _eventMessages[i].Instance,
                };

                eventsArray[i] = eventInstance;
            }
        }

#pragma warning disable CA2000 // Dispose objects before losing scope
        var instanceMessage = new InstanceMessage(
            streamingDataArray,
            entitiesArray,
            eventsArray,
            relationshipsArray,
            streamingDataCount,
            _totalStreamingDataCount,
            entitiesCount,
            eventsCount,
            linkCount,
            messageAction,
            true)
        {
            Sidecar = _sidecar?.BuildInstance(null, _dynamicMessages.Keys),
        };
#pragma warning restore CA2000 // Dispose objects before losing scope

        _flush(instanceMessage);

        // Cleared only after a successful handoff, so a final flush after a failed one resends the whole batch.
        _staticMessages = null;
        _eventMessages = null;
        _relationships = null;
        _totalStreamingDataCount = 0;
        _batch.Clear();
        _dynamicMessages.Clear();
        _lastFlush = Environment.TickCount;
    }

    private bool FlushDue()
    {
        return Environment.TickCount - _lastFlush >= _maxFlushTime && _batch.Count > 0;
    }

    private void ProcessIncomingData(DataMessage data)
    {
        if (data.PartitionKey != null)
        {
            var dynamicValues = GetValuesCollectionFromDynamicMessagesWithPartitionKey(data.PartitionKey.Value, data.Id);

            Track(data.Scope)?.AddValues(data.PartitionKey, data.Id, data.Scope, dynamicValues.Count, 1);
            dynamicValues.Add(data.Instance);
            _batch.Add(data.PartitionKey, 1);
            return;
        }

        ref var values = ref CollectionsMarshal.GetValueRefOrAddDefault(_dynamicMessages, data.Id, out var exists);
        if (!exists)
        {
            values = new List<object>(DefaultListCapacity);
        }

        Track(data.Scope)?.AddValues(null, data.Id, data.Scope, values.Count, 1);
        values.Add(data.Instance);
        _totalStreamingDataCount++;
        _batch.Add(null, 1);
    }

    private void ProcessIncomingDataBulkInChunks(BulkDataMessage bulkedData)
    {
        if (bulkedData.PartitionKey != null)
        {
            var dynamicValues = GetValuesCollectionFromDynamicMessagesWithPartitionKey(bulkedData.PartitionKey.Value, bulkedData.Id);

            foreach (var dataValue in bulkedData.Instances)
            {
                Track(bulkedData.Scope)?.AddValues(bulkedData.PartitionKey, bulkedData.Id, bulkedData.Scope, dynamicValues.Count, 1);
                dynamicValues.Add(dataValue);
                _batch.Add(bulkedData.PartitionKey, 1);

                if (_batch.IsFull(bulkedData.PartitionKey))
                {
                    Flush(_messageAction);
                    dynamicValues = GetValuesCollectionFromDynamicMessagesWithPartitionKey(bulkedData.PartitionKey.Value, bulkedData.Id);
                }
            }

            return;
        }

        var values = GetOrCreateValuesCollection(bulkedData.Id);

        foreach (var dataValue in bulkedData.Instances)
        {
            Track(bulkedData.Scope)?.AddValues(null, bulkedData.Id, bulkedData.Scope, values.Count, 1);
            values.Add(dataValue);
            _totalStreamingDataCount++;
            _batch.Add(null, 1);

            if (_batch.IsFull(null))
            {
                Flush(_messageAction);
                values = GetOrCreateValuesCollection(bulkedData.Id);
            }
        }
    }

    private void AddBulkedValues(BulkDataMessage bulkedData)
    {
        if (bulkedData.PartitionKey != null)
        {
            var dynamicValues = GetValuesCollectionFromDynamicMessagesWithPartitionKey(bulkedData.PartitionKey.Value, bulkedData.Id);
            Track(bulkedData.Scope)?.AddValues(bulkedData.PartitionKey, bulkedData.Id, bulkedData.Scope, dynamicValues.Count, bulkedData.Instances.Count);
            dynamicValues.AddRange(bulkedData.Instances);
            _batch.Add(bulkedData.PartitionKey, bulkedData.Instances.Count);
        }
        else
        {
            var instances = GetOrCreateValuesCollection(bulkedData.Id);
            Track(bulkedData.Scope)?.AddValues(null, bulkedData.Id, bulkedData.Scope, instances.Count, bulkedData.Instances.Count);
            instances.AddRange(bulkedData.Instances);
            _totalStreamingDataCount += bulkedData.Instances.Count;
            _batch.Add(null, bulkedData.Instances.Count);
        }
    }

    private List<object> GetOrCreateValuesCollection(string id)
    {
        ref var values = ref CollectionsMarshal.GetValueRefOrAddDefault(_dynamicMessages, id, out var exists);
        if (!exists)
        {
            values = new List<object>(DefaultListCapacity);
        }

        return values;
    }

    private List<object> GetValuesCollectionFromDynamicMessagesWithPartitionKey(PartitionKey partitionKey, string id)
    {
        ref var dictionary = ref CollectionsMarshal.GetValueRefOrAddDefault(_dynamicMessagesWithPartitionKey, partitionKey, out var dictionaryExists);
        if (!dictionaryExists)
        {
            dictionary = new Dictionary<string, List<object>> { { id, new List<object>(DefaultListCapacity) } };
        }

        ref var values = ref CollectionsMarshal.GetValueRefOrAddDefault(dictionary, id, out var valuesExist);
        if (!valuesExist)
        {
            values = new List<object>(DefaultListCapacity);
        }

        return values;
    }

    #endregion
}
