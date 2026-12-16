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
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Dataflow;
using Microsoft.Extensions.Logging;
using AdapterFramework.Data.DataModel;
using AdapterFramework.Data.Framework.Abstractions.DataFlow;
using AdapterFramework.Data.Framework.Abstractions.MessageProcessing.Awaitable;
using AdapterFramework.Data.Framework.Abstractions.Messages;
using AdapterFramework.Data.Framework.Extensions;
using AdapterFramework.Data.Framework.Messages;
using AdapterFramework.Data.Framework.Messages.Awaitable;

namespace AdapterFramework.Data.Framework.DataFlow;

/// <summary>
/// Data flow block that handles serialization and optional compression of passed <see cref="Message"/>.
/// </summary>
public class SerializationBlock : BaseBlock<Message>
{
    private const int EmptyMessageLength = 2;

    // Fraction of the maximum message size aimed at when packing chunks; the margin absorbs size variation between items.
    private const double ChunkFillFactor = 0.90;
    private static readonly Action<ILogger, int, int, Exception> _rangeDeleteTooLarge = LoggerMessage.Define<int, int>(
        LogLevel.Error, new EventId(DataflowEventIds.RangeDeleteTooLarge, nameof(DataflowEventIds.RangeDeleteTooLarge)),
        "A range delete cannot be split. Final byte size {ByteCount}, max {MaxByteCount}.");
    private static readonly Action<ILogger, Exception> _unsupportedRangeDelete = LoggerMessage.Define(
        LogLevel.Error, new EventId(DataflowEventIds.UnsupportedRangeDelete, nameof(DataflowEventIds.UnsupportedRangeDelete)),
        "Range deletes require OMF 2.0. The message was discarded.");
    private readonly BatchingStrategyOptimizer _dataBatchingStrategyOptimizer;
    private readonly BatchingStrategyOptimizer _streamsBatchingStrategyOptimizer;
    private readonly Action<ISerializedOmfMessage> _flushAction;
    private readonly ISerializer _serializer;
    private readonly ICompressor _compressor;
    private readonly IStreamSerializer _streamSerializer;
    private readonly IStreamCompressor _streamCompressor;

    // Only the worker serializes, so one buffer serves every message.
    private readonly MemoryStream _compressionBuffer = new();
    private readonly ILogger _logger;
    private readonly int _maxByteCount;
    private readonly OmfVersion _omfVersion;
    private readonly OmfAwaitableCoordinator _coordinator;
    private readonly Dictionary<ScopeToken, int> _materializationBarrierCounts = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="SerializationBlock"/> class.
    /// </summary>
    /// <param name="dataBatchingStrategyOptimizer">Data batching strategy optimizer instance.</param>
    /// <param name="streamsBatchingStrategyOptimizer">Streams batching strategy optimizer instance.</param>
    /// <param name="maxByteCount">Maximum resulting serialized message size in bytes.</param>
    /// <param name="logger"><see cref="ILogger"/> instance.</param>
    /// <param name="capacity"> The max number of messages that may be buffered by the block. Use <see cref="DataflowBlockOptions"/> unbounded capacity.</param>
    /// <param name="serializer"><see cref="ISerializer"/> service instance used to serialize <see cref="DataType"/>, <see cref="DataStream"/> or <see cref="GroupedDataMessage"/> messages.</param>
    /// <param name="compressor"><see cref="ICompressor"/> service instance used to compress serialized payload before creating <see cref="SerializedOmfMessage"/>.</param>
    /// <param name="flushAction">The action to be performed when <see cref="SerializedOmfMessage"/> message is created.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="omfVersion">Version of OMF to be emitted.</param>
    /// <param name="awaitableCoordinator">The coordinator that tracks awaitable scopes, or <c>null</c> when scopes are not supported.</param>
    public SerializationBlock(
        BatchingStrategyOptimizer dataBatchingStrategyOptimizer,
        BatchingStrategyOptimizer streamsBatchingStrategyOptimizer,
        int maxByteCount,
        ILogger logger,
        int capacity,
        ISerializer serializer,
        ICompressor compressor,
        Action<ISerializedOmfMessage> flushAction,
        CancellationToken token,
        OmfVersion omfVersion = OmfVersion.Omf12,
        OmfAwaitableCoordinator awaitableCoordinator = null)

        // Not single-producer: both grouping blocks and the seal handler's stand-in barrier post here concurrently.
        : base(logger, capacity, false, false, token)
    {
        ThrowHelper.ThrowIfArgumentNull(serializer, nameof(serializer));

        _dataBatchingStrategyOptimizer = dataBatchingStrategyOptimizer;
        _streamsBatchingStrategyOptimizer = streamsBatchingStrategyOptimizer;
        _maxByteCount = maxByteCount;
        _serializer = serializer;
        _compressor = compressor;
        _streamSerializer = serializer as IStreamSerializer;
        _streamCompressor = compressor as IStreamCompressor;
        _flushAction = flushAction;
        _logger = logger;
        _omfVersion = omfVersion;
        _coordinator = awaitableCoordinator;
    }

    /// <inheritdoc/>
    protected override void Handle(Message message)
    {
        switch (message)
        {
            case RangeDeleteMessage rangeDelete:
                ProcessRangeDelete(rangeDelete);
                break;
            case InstanceMessage instanceMessage:
                using (instanceMessage)
                {
                    ProcessInstance(instanceMessage);
                }

                break;
            case SchemaMessage schemaMessage:
                using (schemaMessage)
                {
                    ProcessSchema(schemaMessage);
                }

                break;
            case OmfMessage<DataType> omfTypes:
                Process(omfTypes.Count, omfTypes.Values, MessageType.Type, omfTypes.MessageAction);
                break;
            case OmfMessage<DataStream> omfContainers:
                Process(omfContainers.Count, omfContainers.Values, MessageType.Container, omfContainers.MessageAction);
                break;
            case OmfMessage<StaticStreamData> staticStreamData:
                Process(staticStreamData.Count, staticStreamData.Values, MessageType.StaticData, staticStreamData.MessageAction);
                break;
            case OmfMessage<DynamicStreamData> dynamicStreamData:
                Process(dynamicStreamData.Count, dynamicStreamData.Values, MessageType.DynamicData, dynamicStreamData.MessageAction, dynamicStreamData.PartitionKey);
                break;
            case ScopeMaterializationBarrier barrier:
                ProcessMaterializationBarrier(barrier);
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

    private static int GetStreamDataValuesCount<T>(ArraySegment<T> items, MessageType type)
    {
        if (type != MessageType.StaticData && type != MessageType.DynamicData && type != MessageType.Instance)
        {
            return 0;
        }

        var numItems = 0;

        foreach (var item in items)
        {
            if (item is StreamData streamData)
            {
                numItems += streamData.Values is ICollection<object> valuesCollection
                    ? valuesCollection.Count
                    : streamData.Values.Count();
            }
        }

        return numItems;
    }

    private static OmfResourceCounts GetStreamValueResourceCounts(MessageType messageType, int streamValueCount) =>
        messageType == MessageType.Instance ? new OmfResourceCounts(streamValueCount, 0, 0) : default;

    private static OmfResourceCounts GetInstanceResourceCounts<T>(int count)
    {
        if (typeof(T) == typeof(StaticStreamData))
        {
            return new OmfResourceCounts(0, count, 0);
        }

        if (typeof(T) == typeof(Event))
        {
            return new OmfResourceCounts(0, 0, count);
        }

        // Relationships are not counted as a resource.
        return default;
    }

    private void ProcessRangeDelete(RangeDeleteMessage message)
    {
        if (_omfVersion != OmfVersion.Omf20)
        {
            _unsupportedRangeDelete(_logger, null);
            return;
        }

        // Match the public processor's byte-array preflight: streaming compression can produce a different size.
        // Keep checking the limit here for messages posted directly to the block.
        var bytes = SerializeAndCompressBuffered(new Dictionary<string, RangeDeleteMessage[]>
        {
            ["streamingdata"] = [message],
        });
        if (bytes.Length > _maxByteCount)
        {
            _rangeDeleteTooLarge(_logger, bytes.Length, _maxByteCount, null);
            if (message.Scope is { } discardedScope)
            {
                _coordinator?.RecordItemsDiscarded(discardedScope, 1, new OmfOutcomeReason(
                    OmfReasonCode.ItemTooLarge,
                    string.Create(CultureInfo.InvariantCulture, $"A range delete serializes to {bytes.Length} bytes, more than the maximum of {_maxByteCount}.")));
            }

            return;
        }

        // The number of values removed is unknown; do not report the range as an inserted value.
        Flush(0, MessageType.Instance, bytes, MessageAction.Delete, message.PartitionKey,
            membership: message.Scope is { } scope ? new Dictionary<ScopeToken, int> { [scope] = 1 } : null);
    }

    private void ProcessInstance(InstanceMessage message)
    {
        var sidecar = message.Sidecar;
        ArraySegment<StreamData> streamingDataSegment = default;
        ArraySegment<StaticStreamData> entitiesSegment = default;
        ArraySegment<Event> eventsSegment = default;
        ArraySegment<Link> relationshipsSegment = default;

        if (message.StreamingDataObjectCount > 0)
        {
            streamingDataSegment = new ArraySegment<StreamData>(message.StreamingData, 0, message.StreamingDataObjectCount);
        }

        if (message.EntitiesCount > 0)
        {
            entitiesSegment = new ArraySegment<StaticStreamData>(message.Entities, 0, message.EntitiesCount);
        }

        if (message.EventsCount > 0)
        {
            eventsSegment = new ArraySegment<Event>(message.Events, 0, message.EventsCount);
        }

        if (message.RelationshipCount > 0)
        {
            relationshipsSegment = new ArraySegment<Link>(message.Relationships, 0, message.RelationshipCount);
        }

        var bytes = SerializeAndCompress(new InstanceMessageWrapper
        {
            StreamingData = streamingDataSegment,
            Entities = entitiesSegment,
            Events = eventsSegment,
            Relationships = relationshipsSegment,
        });

        var byteCount = bytes.Length;
        var over = byteCount > _maxByteCount;
        var instanceItemCount = message.StreamingDataTotalCount + message.EntitiesCount + message.EventsCount + message.RelationshipCount;

        if (over)
        {
            _logger.LogTrace("The Instance message has {EventsCount} events, {EntitiesCount} entities, {RelationshipCount} links, and {StreamingDataTotalCount} streaming data values. Total byte count {ByteCount} is larger than {MaxByteCount}. The message will be split and flushed in chunks if any part is still oversize.", message.EventsCount, message.EntitiesCount, message.RelationshipCount, message.StreamingDataTotalCount, byteCount, _maxByteCount);

            if (message.EventsCount > 0 || message.EntitiesCount > 0 || message.RelationshipCount > 0)
            {
                // Without streaming data the full payload is exactly the payload without streaming data.
                var bytesWithoutStreamingData = message.StreamingDataObjectCount > 0
                    ? SerializeAndCompress(new InstanceMessageWrapper
                    {
                        Events = eventsSegment,
                        Entities = entitiesSegment,
                        Relationships = relationshipsSegment,
                    })
                    : bytes;

                if (bytesWithoutStreamingData.Length > _maxByteCount)
                {
                    FlushInstancesCollocated(message, bytesWithoutStreamingData.Length);
                }
                else // if Events + Entities + Relationships not oversize
                {
                    Flush(message.EventsCount + message.EntitiesCount + message.RelationshipCount, MessageType.Instance, bytesWithoutStreamingData, message.MessageAction,
                        resourceCounts: new OmfResourceCounts(0, message.EntitiesCount, message.EventsCount),
                        membership: DiscreteMembership(message));
                }
            }

            if (message.StreamingDataObjectCount > 0)
            {
                // Without events, entities and relationships the full payload is exactly the streaming data payload.
                var streamingDataBytes = message.EventsCount > 0 || message.EntitiesCount > 0 || message.RelationshipCount > 0
                    ? SerializeAndCompress(new InstanceMessageWrapper
                    {
                        StreamingData = streamingDataSegment,
                    })
                    : bytes;

                if (streamingDataBytes.Length > _maxByteCount)
                {
                    _logger.LogTrace("The Instance message's StreamingData byte count {StreamingDataByteCount} is larger than {MaxByteCount}. Flushing the StreamingData in chunks.", streamingDataBytes.Length, _maxByteCount);
                    FlushInChunks(streamingDataSegment, streamingDataBytes.Length, new Slice(sidecar, ScopeSidecarKind.StreamingData), StreamingDataChunks(message.MessageAction, message.PartitionKey));
                }
                else
                {
                    Flush(message.StreamingDataTotalCount, MessageType.Instance, streamingDataBytes, message.MessageAction, message.PartitionKey,
                        new OmfResourceCounts(message.StreamingDataTotalCount, 0, 0),
                        Membership(sidecar, ScopeSidecarKind.StreamingData, message.StreamingDataObjectCount));
                }
            }
        }
        else // if the whole Instance message is not oversize
        {
            Flush(instanceItemCount, MessageType.Instance, bytes, message.MessageAction, message.PartitionKey,
                new OmfResourceCounts(message.StreamingDataTotalCount, message.EntitiesCount, message.EventsCount),
                Membership(sidecar, ScopeSidecarKind.StreamingData, message.StreamingDataObjectCount, DiscreteMembership(message)));
        }

        // OMF 2.0 instance messages participate in batch optimization.
        if (instanceItemCount > 0)
        {
            _dataBatchingStrategyOptimizer?.Update(instanceItemCount, byteCount, over);
        }
    }

    /// <summary>
    /// Splits events, entities and relationships into chunks so that every relationship is flushed in the same
    /// message as the event/entity its source references.
    /// </summary>
    private void FlushInstancesCollocated(InstanceMessage message, int byteCount)
    {
        using var groups = InstanceGroups.Create(message);
        var oversize = new OversizeGroupStats();

        SplitInstanceGroups(groups, 0, groups.GroupCount, byteCount, message.MessageAction, oversize);

        if (oversize.GroupCount > 0)
        {
            _logger.LogWarning("{GroupCount} groups of related events, entities and relationships ({ItemCount} items in total) are larger than {MaxByteCount} bytes. They were split and their relationships may not be collocated with the instances they reference.", oversize.GroupCount, oversize.ItemCount, _maxByteCount);
        }
    }

    private void SplitInstanceGroups(InstanceGroups groups, int groupStart, int groupEnd, int byteCount, MessageAction messageAction, OversizeGroupStats oversize)
    {
        // Items differ in size across the sorted groups (e.g. an event with its links vs. a lone entity), so the number of items
        // which fit in a message is derived from the measured size of the previous attempt and refined as the groups are consumed.
        var bytesPerItem = (double)byteCount / Math.Max(1, groups.ItemCount(groupStart, groupEnd));
        var chunkStart = groupStart;

        while (chunkStart < groupEnd)
        {
            var targetItemCount = Math.Max(1, (int)(_maxByteCount * ChunkFillFactor / bytesPerItem));
            var chunkEnd = chunkStart;
            var chunkItemCount = 0;

            // Cut only on group boundaries; a chunk always holds at least one group.
            while (chunkEnd < groupEnd)
            {
                var groupItemCount = groups.ItemCount(chunkEnd, chunkEnd + 1);

                if (chunkItemCount > 0 && chunkItemCount + groupItemCount > targetItemCount)
                {
                    break;
                }

                chunkItemCount += groupItemCount;
                chunkEnd++;
            }

            var chunk = groups.CreateWrapper(chunkStart, chunkEnd);
            var bytes = SerializeAndCompress(chunk);
            bytesPerItem = (double)bytes.Length / Math.Max(1, chunkItemCount);

            if (bytes.Length <= _maxByteCount)
            {
                var membership = new Slice(groups.Sidecar, ScopeSidecarKind.Events).Membership(chunk.Events.Offset, chunk.Events.Count);
                if (membership is not null)
                {
                    groups.Sidecar.AddEntries(ScopeSidecarKind.Entities, chunk.Entities.Offset, chunk.Entities.Count, membership);
                    groups.Sidecar.AddEntries(ScopeSidecarKind.Relationships, chunk.Relationships.Offset, chunk.Relationships.Count, membership);
                }

                Flush(chunkItemCount, MessageType.Instance, bytes, messageAction, resourceCounts: new OmfResourceCounts(0, chunk.Entities.Count, chunk.Events.Count),
                    membership: membership);
                chunkStart = chunkEnd;
            }
            else if (chunkEnd - chunkStart == 1)
            {
                FlushOversizeInstanceGroup(groups, chunkStart, bytes.Length, messageAction, oversize);
                chunkStart = chunkEnd;
            }

            // Otherwise the chunk was too big: try again with a smaller one, using the size just measured.
        }
    }

    private void FlushOversizeInstanceGroup(InstanceGroups groups, int group, int byteCount, MessageAction messageAction, OversizeGroupStats oversize)
    {
        var itemCount = groups.ItemCount(group, group + 1);
        var wrapper = groups.CreateWrapper(group, group + 1);
        var eventSlice = new Slice(groups.Sidecar, ScopeSidecarKind.Events, wrapper.Events.Offset);
        var entitySlice = new Slice(groups.Sidecar, ScopeSidecarKind.Entities, wrapper.Entities.Offset);
        var relationshipSlice = new Slice(groups.Sidecar, ScopeSidecarKind.Relationships, wrapper.Relationships.Offset);

        if (itemCount <= 1)
        {
            _logger.LogError("One Instance item is too big to be sent and cannot be reduced. Final byte size {ByteCount}, max {MaxByteCount}.", byteCount, _maxByteCount);
            Discard(eventSlice, 0, wrapper.Events.Count, byteCount);
            Discard(entitySlice, 0, wrapper.Entities.Count, byteCount);
            Discard(relationshipSlice, 0, wrapper.Relationships.Count, byteCount);
            return;
        }

        oversize.GroupCount++;
        oversize.ItemCount += itemCount;

        if (wrapper.Events.Count > 0)
        {
            FlushInChunks(wrapper.Events, byteCount, eventSlice, InstanceChunks<Event>(chunk => new InstanceMessageWrapper { Events = chunk }, messageAction));
        }

        if (wrapper.Entities.Count > 0)
        {
            FlushInChunks(wrapper.Entities, byteCount, entitySlice, InstanceChunks<StaticStreamData>(chunk => new InstanceMessageWrapper { Entities = chunk }, messageAction));
        }

        if (wrapper.Relationships.Count > 0)
        {
            FlushInChunks(wrapper.Relationships, byteCount, relationshipSlice, InstanceChunks<Link>(chunk => new InstanceMessageWrapper { Relationships = chunk }, messageAction));
        }
    }

    private void ProcessSchema(SchemaMessage message)
    {
        var sidecar = message.Sidecar;
        ArraySegment<DataType> typesSegment = null;
        ArraySegment<DataStream> streamsSegment = null;
        ArraySegment<Link> relationshipsSegment = null;

        if (message.TypeCount > 0)
        {
            typesSegment = new ArraySegment<DataType>(message.Types, 0, message.TypeCount);
        }

        if (message.ContainerCount > 0)
        {
            streamsSegment = new ArraySegment<DataStream>(message.Containers, 0, message.ContainerCount);
        }

        if (message.RelationshipCount > 0)
        {
            relationshipsSegment = new ArraySegment<Link>(message.Relationships, 0, message.RelationshipCount);
        }

        var bytes = SerializeAndCompress(new SchemaMessageWrapper
        {
            Types = typesSegment,
            Streams = streamsSegment,
            Relationships = relationshipsSegment,
        });

        var byteCount = bytes.Length;
        var over = byteCount > _maxByteCount;
        var count = message.TypeCount + message.ContainerCount + message.RelationshipCount;

        if (over)
        {
            _logger.LogTrace("The Schema message has {TypeCount} types, {ContainerCount} streams and {RelationshipCount} links. Total byte count {ByteCount} is larger than {MaxByteCount}. The message will be split by the types part, streams part and links part, and be flushed in chunks if any part is still oversize.", message.TypeCount, message.ContainerCount, message.RelationshipCount, byteCount, _maxByteCount);

            if (message.TypeCount > 0)
            {
                var typesBytes = SerializeAndCompress(new SchemaMessageWrapper { Types = typesSegment, });

                if (typesBytes.Length > _maxByteCount)
                {
                    FlushInChunks(typesSegment, typesBytes.Length, new Slice(sidecar, ScopeSidecarKind.Types),
                        SchemaChunks<DataType>(chunk => new SchemaMessageWrapper { Types = chunk }, message.MessageAction, message.PartitionKey));
                }
                else
                {
                    Flush(message.TypeCount, MessageType.Schema, typesBytes, message.MessageAction, message.PartitionKey,
                        membership: Membership(sidecar, ScopeSidecarKind.Types, message.TypeCount));
                }
            }

            if (message.ContainerCount > 0)
            {
                var streamsBytes = SerializeAndCompress(new SchemaMessageWrapper { Streams = streamsSegment, });

                if (streamsBytes.Length > _maxByteCount)
                {
                    FlushInChunks(streamsSegment, streamsBytes.Length, new Slice(sidecar, ScopeSidecarKind.Containers),
                        SchemaChunks<DataStream>(chunk => new SchemaMessageWrapper { Streams = chunk }, message.MessageAction, message.PartitionKey));
                }
                else
                {
                    Flush(message.ContainerCount, MessageType.Schema, streamsBytes, message.MessageAction, message.PartitionKey,
                        membership: Membership(sidecar, ScopeSidecarKind.Containers, message.ContainerCount));
                }
            }

            if (message.RelationshipCount > 0)
            {
                var linksBytes = SerializeAndCompress(new SchemaMessageWrapper { Relationships = relationshipsSegment, });

                if (linksBytes.Length > _maxByteCount)
                {
                    FlushInChunks(relationshipsSegment, linksBytes.Length, new Slice(sidecar, ScopeSidecarKind.Relationships),
                        SchemaChunks<Link>(chunk => new SchemaMessageWrapper { Relationships = chunk }, message.MessageAction, message.PartitionKey));
                }
                else
                {
                    Flush(message.RelationshipCount, MessageType.Schema, linksBytes, message.MessageAction, message.PartitionKey,
                        membership: Membership(sidecar, ScopeSidecarKind.Relationships, message.RelationshipCount));
                }
            }
        }
        else
        {
            Flush(count, MessageType.Schema, bytes, message.MessageAction, message.PartitionKey, membership: Membership(sidecar, ScopeSidecarKind.Types, message.TypeCount,
                Membership(sidecar, ScopeSidecarKind.Containers, message.ContainerCount, Membership(sidecar, ScopeSidecarKind.Relationships, message.RelationshipCount))));
        }

        if (count > 0)
        {
            _streamsBatchingStrategyOptimizer?.Update(count, byteCount, over);
        }
    }

    private void Process<T>(
        int count,
        T[] array,
        MessageType messageType,
        MessageAction messageAction,
        PartitionKey? partitionKey = null)
    {
        var bytes = SerializeAndCompress(array);

        var byteCount = bytes.Length;

        var over = byteCount > _maxByteCount;

        if (over)
        {
            FlushInChunks(new ArraySegment<T>(array), byteCount, default, OmfDataChunks<T>(messageType, messageAction, partitionKey));
        }
        else
        {
            Flush(count, messageType, bytes, messageAction, partitionKey);
        }

        // For OMF 1.2, optimizer feedback is driven by dynamic data and container messages.
        // OMF 2.0 uses instance and schema message feedback in their dedicated handlers.
        if (messageType == MessageType.DynamicData)
        {
            _dataBatchingStrategyOptimizer?.Update(count, byteCount, over);
        }
        else if (messageType == MessageType.Container)
        {
            _streamsBatchingStrategyOptimizer?.Update(count, byteCount, over);
        }
    }

    private byte[] SerializeAndCompress<T>(T value)
    {
        if (_streamSerializer is null || _streamCompressor is null)
        {
            return SerializeAndCompressBuffered(value);
        }

        // Compress while serializing, so a large payload is never held in memory uncompressed.
        try
        {
            using (var compression = _streamCompressor.CreateCompressionStream(_compressionBuffer))
            {
                _streamSerializer.Serialize(compression, value);
            }

            return _compressionBuffer.ToArray();
        }
        finally
        {
            _compressionBuffer.SetLength(0);
            // Allow geometric growth for valid payloads, but don't retain an oversized batch's buffer.
            if (_compressionBuffer.Capacity > 2L * _maxByteCount)
            {
                _compressionBuffer.Capacity = 0;
            }
        }
    }

    private byte[] SerializeAndCompressBuffered<T>(T value)
    {
        var bytes = _serializer.Serialize(value);
        return _compressor?.Compress(bytes) ?? bytes;
    }

    /// <summary>
    /// Splits <paramref name="items"/> into evenly sized chunks and flushes each one, splitting again any chunk that is still too large.
    /// </summary>
    /// <param name="items">The items to send.</param>
    /// <param name="byteCount">The serialized size the number of chunks is estimated from.</param>
    /// <param name="slice">Locates the first item within the grouped message, for scope tracking.</param>
    /// <param name="chunks">Serializes and flushes a chunk, and handles a single item that is too large on its own.</param>
    private void FlushInChunks<T>(ArraySegment<T> items, int byteCount, Slice slice, ChunkHandlers<T> chunks)
    {
        if (items.Count == 0)
        {
            return;
        }

        var chunkCount = (byteCount / _maxByteCount) + 1;
        var chunkLength = (items.Count + chunkCount - 1) / chunkCount;

        for (var offset = 0; offset < items.Count; offset += chunkLength)
        {
            var chunk = items.Slice(offset, Math.Min(chunkLength, items.Count - offset));
            var chunkSlice = slice.At(offset);
            var bytes = chunks.Serialize(chunk);

            if (bytes.Length > _maxByteCount)
            {
                if (chunk.Count == 1)
                {
                    chunks.FlushOversizeItem(chunk[0], bytes.Length, chunkSlice);
                }
                else
                {
                    FlushInChunks(chunk, bytes.Length, chunkSlice, chunks);
                }
            }
            else if (bytes.Length <= EmptyMessageLength)
            {
                // Do not flush a "[]" message.
                DiscardEmptyBody(chunkSlice.Membership(0, chunk.Count));
            }
            else
            {
                chunks.Flush(chunk, bytes, chunkSlice);
            }
        }
    }

    private ChunkHandlers<T> SchemaChunks<T>(Func<ArraySegment<T>, SchemaMessageWrapper> wrap, MessageAction messageAction, PartitionKey? partitionKey) => new(
        chunk => SerializeAndCompress(wrap(chunk)),
        (chunk, bytes, slice) => Flush(chunk.Count, MessageType.Schema, bytes, messageAction, partitionKey, membership: slice.Membership(0, chunk.Count)),
        (_, byteCount, slice) => DiscardOversizeItem(typeof(T).Name, byteCount, slice));

    private ChunkHandlers<T> InstanceChunks<T>(Func<ArraySegment<T>, InstanceMessageWrapper> wrap, MessageAction messageAction) => new(
        chunk => SerializeAndCompress(wrap(chunk)),
        (chunk, bytes, slice) => Flush(chunk.Count, MessageType.Instance, bytes, messageAction, resourceCounts: GetInstanceResourceCounts<T>(chunk.Count),
            membership: slice.Membership(0, chunk.Count)),
        (_, byteCount, slice) => DiscardOversizeItem(typeof(T).Name, byteCount, slice));

    private ChunkHandlers<StreamData> StreamingDataChunks(MessageAction messageAction, PartitionKey? partitionKey) => new(
        chunk => SerializeAndCompress(new InstanceMessageWrapper { StreamingData = chunk }),
        (chunk, bytes, slice) =>
        {
            var valueCount = GetStreamDataValuesCount(chunk, MessageType.Instance);
            Flush(valueCount, MessageType.Instance, bytes, messageAction, partitionKey, new OmfResourceCounts(valueCount, 0, 0), slice.Membership(0, chunk.Count));
        },
        (streamData, byteCount, slice) => FlushValuesInChunks(streamData, byteCount, MessageType.Instance, messageAction, partitionKey, slice.ValuesOfFirstStream()));

    // OMF 1.2 types, containers and data. Only OMF 1.2 gets here, and it has no scopes to report discards to.
    private ChunkHandlers<T> OmfDataChunks<T>(MessageType messageType, MessageAction messageAction, PartitionKey? partitionKey) => new(
        chunk => SerializeAndCompress<IEnumerable<T>>(chunk),
        (chunk, bytes, slice) =>
        {
            var valueCount = GetStreamDataValuesCount(chunk, messageType);
            Flush(valueCount, messageType, bytes, messageAction, partitionKey, GetStreamValueResourceCounts(messageType, valueCount), slice.Membership(0, chunk.Count));
        },
        (item, byteCount, slice) =>
        {
            if (item is StreamData streamData)
            {
                FlushValuesInChunks(streamData, byteCount, messageType, messageAction, partitionKey, slice.ValuesOfFirstStream());
            }
            else
            {
                _logger.LogError("One message of type {Type} is too big to be sent and cannot be reduced. Final byte size {ByteCount}, max {MaxByteCount}.", messageType, byteCount, _maxByteCount);
            }
        });

    /// <summary>
    /// Sends the values of one stream that is too large for a single message as several messages for the same stream.
    /// </summary>
    private void FlushValuesInChunks(StreamData streamData, int byteCount, MessageType messageType, MessageAction messageAction, PartitionKey? partitionKey, Slice slice) =>
        FlushInChunks(new ArraySegment<object>([.. streamData.Values]), byteCount, slice, new ChunkHandlers<object>(
            chunk =>
            {
                streamData.Values = chunk;
                return messageType == MessageType.Instance
                    ? SerializeAndCompress(new InstanceMessageWrapper { StreamingData = new ArraySegment<StreamData>([streamData]) })
                    : SerializeAndCompress(new[] { streamData });
            },
            (chunk, bytes, chunkSlice) => Flush(chunk.Count, messageType, bytes, messageAction, partitionKey, GetStreamValueResourceCounts(messageType, chunk.Count),
                chunkSlice.Membership(0, chunk.Count)),
            (_, valueByteCount, chunkSlice) =>
            {
                _logger.LogError("One message of type OmfData is too big to be sent and cannot be reduced. Final byte size {ByteCount}, max {MaxByteCount}.", valueByteCount, _maxByteCount);
                Discard(chunkSlice, 0, 1, valueByteCount);
            }));

    private void DiscardOversizeItem(string typeName, int byteCount, Slice slice)
    {
        _logger.LogError("One {Type} is too big to be sent and cannot be reduced. Final byte size {ByteCount}, max {MaxByteCount}.", typeName, byteCount, _maxByteCount);
        Discard(slice, 0, 1, byteCount);
    }

    private void Flush(
        int count,
        MessageType messageType,
        byte[] bytes,
        MessageAction messageAction,
        PartitionKey? partitionKey = null,
        OmfResourceCounts resourceCounts = default,
        Dictionary<ScopeToken, int> membership = null)
    {
        var message = new SerializedOmfMessage(messageType, bytes, messageAction, count, _omfVersion, partitionKey)
        {
            // OMF 1.3 also uses instance messages, but per-resource egress rates are only published for OMF 2.0 and later.
            // Deletes still count toward IORate through ItemCount, but not toward the resource rates, matching EventCount.
            ResourceCounts = _omfVersion >= OmfVersion.Omf20 && messageAction != MessageAction.Delete ? resourceCounts : default,
        };
        if (_coordinator is not null && membership?.Count > 0)
        {
            var serializedMessageId = Guid.NewGuid();
            try
            {
                _coordinator.RegisterBody(serializedMessageId, membership);
                message.SerializedMessageId = serializedMessageId;
            }
            catch (Exception ex)
            {
                // Tracking failures must not stop delivery. The unregistered items surface as a count mismatch when the scope materializes.
                _logger.LogError(ex, "Failed to register a serialized message for acceptance tracking. The message will still be sent.");
            }
        }

        _flushAction(message);
    }

    private static Dictionary<ScopeToken, int> Membership(ScopeSidecar sidecar, ScopeSidecarKind kind, int count, Dictionary<ScopeToken, int> membership = null)
    {
        if (sidecar is null || count <= 0)
        {
            return membership;
        }

        membership ??= [];
        sidecar.AddEntries(kind, 0, count, membership);
        return membership;
    }

    private static Dictionary<ScopeToken, int> DiscreteMembership(InstanceMessage message) =>
        Membership(message.Sidecar, ScopeSidecarKind.Events, message.EventsCount,
            Membership(message.Sidecar, ScopeSidecarKind.Entities, message.EntitiesCount,
                Membership(message.Sidecar, ScopeSidecarKind.Relationships, message.RelationshipCount)));

    private void Discard(Slice slice, int start, int count, int byteCount)
    {
        var membership = slice.Membership(start, count);
        if (_coordinator is null || membership is null)
        {
            return;
        }

        var reason = new OmfOutcomeReason(
            OmfReasonCode.ItemTooLarge,
            string.Create(CultureInfo.InvariantCulture, $"An item serializes to {byteCount} bytes, more than the maximum of {_maxByteCount}."));
        foreach (var (scope, itemCount) in membership)
        {
            _coordinator.RecordItemsDiscarded(scope, itemCount, reason);
        }
    }

    private void DiscardEmptyBody(Dictionary<ScopeToken, int> membership)
    {
        if (_coordinator is null || membership is null)
        {
            return;
        }

        var reason = new OmfOutcomeReason(OmfReasonCode.EmptyBody, "Items serialized to an empty body, which isn't sent.");
        foreach (var (scope, itemCount) in membership)
        {
            _coordinator.RecordItemsDiscarded(scope, itemCount, reason);
        }
    }

    private void ProcessMaterializationBarrier(ScopeMaterializationBarrier barrier)
    {
        _materializationBarrierCounts.TryGetValue(barrier.Scope, out var received);
        if (++received < barrier.ExpectedBarrierCount)
        {
            _materializationBarrierCounts[barrier.Scope] = received;
            return;
        }

        _materializationBarrierCounts.Remove(barrier.Scope);
        _coordinator?.CloseMaterialization(barrier.Scope);
    }

    /// <summary>
    /// Locates an array being chunked within the grouped message whose <see cref="ScopeSidecar"/> describes it.
    /// </summary>
    /// <param name="Sidecar">The sidecar of the grouped message, or <c>null</c> when no item belongs to a scope.</param>
    /// <param name="Kind">The list the array was taken from.</param>
    /// <param name="Offset">The position of the array's first entry in the message's list, or of its first value in the stream's values.</param>
    /// <param name="Stream">The stream whose values the array holds, or -1 when the array holds entries.</param>
    private readonly record struct Slice(ScopeSidecar Sidecar, ScopeSidecarKind Kind, int Offset = 0, int Stream = -1)
    {
        public Slice At(int offset) => this with { Offset = Offset + offset };

        public Slice ValuesOfFirstStream() => this with { Kind = ScopeSidecarKind.StreamingData, Stream = Offset, Offset = 0 };

        public Dictionary<ScopeToken, int> Membership(int start, int count)
        {
            if (Sidecar is null)
            {
                return null;
            }

            var membership = new Dictionary<ScopeToken, int>();
            if (Stream >= 0)
            {
                Sidecar.AddValues(Stream, Offset + start, count, membership);
            }
            else
            {
                Sidecar.AddEntries(Kind, Offset + start, count, membership);
            }

            return membership;
        }
    }

    /// <summary>
    /// How <see cref="FlushInChunks{T}"/> serializes and flushes the chunks of one kind of item.
    /// </summary>
    /// <param name="Serialize">Serializes and compresses a chunk.</param>
    /// <param name="Flush">Flushes a chunk that fits in a message.</param>
    /// <param name="FlushOversizeItem">Handles a single item that is too large on its own, given its serialized size.</param>
    private sealed record ChunkHandlers<T>(
        Func<ArraySegment<T>, byte[]> Serialize,
        Action<ArraySegment<T>, byte[], Slice> Flush,
        Action<T, int, Slice> FlushOversizeItem);

    /// <summary>
    /// Counts the groups of related instances which were too large for a single message and had to be split.
    /// </summary>
    private sealed class OversizeGroupStats
    {
        public int GroupCount { get; set; }

        public int ItemCount { get; set; }
    }
}
