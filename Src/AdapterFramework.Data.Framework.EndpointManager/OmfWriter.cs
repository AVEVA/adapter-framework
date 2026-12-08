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
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using AdapterFramework.Data.DataModel;
using AdapterFramework.Data.Framework.Abstractions.Buffering;
using AdapterFramework.Data.Framework.Abstractions.Configuration;
using AdapterFramework.Data.Framework.Abstractions.DataFlow;
using AdapterFramework.Data.Framework.Abstractions.HttpCommunication;
using AdapterFramework.Data.Framework.Abstractions.Messages;
using AdapterFramework.Data.Framework.Abstractions.MessageProcessing.Awaitable;
using AdapterFramework.Data.Framework.Abstractions.Security;
using AdapterFramework.Data.Framework.Abstractions.Services;
using AdapterFramework.Data.Framework.Buffering;
using AdapterFramework.Data.Framework.Extensions;
using AdapterFramework.Data.Framework.Messages.Awaitable;
using AdapterFramework.Data.Framework.PersistentQueue.Queue;
using Polly;
using Polly.Contrib.WaitAndRetry;
using static AdapterFramework.Data.Framework.Buffering.BufferingConstants;

namespace AdapterFramework.Data.Framework.EndpointManager;

/// <summary>
/// Provides methods to send OMF messages.
/// </summary>
public class OmfWriter : IOmfWriter
{
    #region Constants

    /// <summary>
    /// The number of retries in one send of a body before the body is requeued.
    /// </summary>
    internal const int MaxBackoffRetryCount = 50;

    private const int MaxMetadataFilesCount = 3;
    private const string RequestNotRetriedMessage = "This request will not be retried. For more information, increase LogLevel to Debug and regenerate the request.";
    private const string PartiallyProcessedMessage = "The endpoint may have processed parts of the message successfully.";
    private const string BadRequestLogMessage = "Endpoint {0} returned \"Bad Request\" response, most likely indicating a malformed OMF message. No parts of this message were processed. " + RequestNotRetriedMessage;
    private const string ConflictRequestLogMessage = "Endpoint {0} returned \"Conflict\" response, indicating that an attempt to change at least one immutable property on OMF information was made. " + PartiallyProcessedMessage + " " + RequestNotRetriedMessage;
    private const string NotImplementedLogMessage = "Endpoint {0} returned \"Not Implemented\" response, indicating that message used one or more OMF features that are not supported by the endpoint. " + PartiallyProcessedMessage + " " + RequestNotRetriedMessage;
    private const string InternalServerErrorLogMessage = "Endpoint {0} returned \"Internal Server Error\" response, indicating that message processing failed on the server. " + PartiallyProcessedMessage + " " + RequestNotRetriedMessage;
    private const string ForbiddenErrorLogMessage = "Endpoint {0} returned \"Forbidden\" response, indicating that message processing failed on the server. " + PartiallyProcessedMessage + " " + RequestNotRetriedMessage;
    private const string NotFoundErrorLogMessage = "Endpoint {0} returned \"Not Found\" response, indicating that message processing failed on the server. " + PartiallyProcessedMessage + " " + RequestNotRetriedMessage;
    private const string GenericErrorRequestMessage = "Endpoint {0} returned an error response. " + RequestNotRetriedMessage;
    private const string SentMessageDebugMessage = "The request that was sent to the endpoint: {SentMessageBody}";
    private const string EndpointErrorClearedMessage = "Error has been resolved and data will be successfully processed by {Uri}.";
    private const string EndpointInErrorMessage = "No data from this adapter will be successfully processed by endpoint {Uri} until error is resolved.";
    private const string LeasedMessageDiscardedMessage = "A {MessageType} message sent to endpoint {Uri} had already been discarded from the buffer by retention. No other buffered message was removed.";
    private const string ContentRejectedLogMessage = "Endpoint {0} refused the message body itself (\"Payload Too Large\" or \"Unprocessable Content\"). Sending the same body again can't succeed. " + RequestNotRetriedMessage;
    private const string BodyGivenUpMessage = "Gave up on a {MessageType} message of {BodySizeBytes} bytes sent to endpoint {Endpoint} after {Attempts} attempts. {SuspectAttempts} of them returned {StatusCode}, a status that may be caused by the message's content, the first at {FirstSuspectAtUtc:O}. The message was removed from the buffer and the next message will be sent. The writer won't give up on another message until the endpoint accepts one.";
    private const string GiveUpHeldMessage = "A {MessageType} message sent to endpoint {Endpoint} reached the give-up limits after {Attempts} attempts, but the writer already gave up on a message and the endpoint hasn't accepted any message since. The endpoint may be failing every message, so this message will be retried until the endpoint accepts a message.";

    #endregion

    #region Private Fields

    private readonly ILogger _logger;
    private readonly ISerializer _serializer;
    private readonly ICompressor _compressor;
    private readonly IClient _client;
    private readonly BackedUpOmfMessageQueue _metadataQueue;
    private readonly BackedUpOmfMessageQueue _dataQueue;
    private readonly FileQueue _metadataFileQueue;
    private readonly FileQueue _dataFileQueue;
    private readonly PersistentOmfMessageQueue _persistentMetadataQueue;
    private readonly PersistentOmfMessageQueue _persistentDataQueue;
    private readonly Task _bufferConsumerTask;
    private readonly CancellationTokenSource _writerCts;
    private readonly TimeSpan _maxRetryDelay = TimeSpan.FromMinutes(5);
    private readonly TimeSpan _retryFirstDelay = TimeSpan.FromSeconds(1);
    private readonly OmfWriterType _writerType;
    private readonly OmfAwaitableCoordinator _awaitableCoordinator;
    private readonly OmfWriterRetryOptions _retryOptions;

    private Action<bool> _statusUpdateCallback = obj => { };
    private IEndpointConfiguration _configuration;
    private bool _endpointInError;
    private bool _firstStatusSent;
    private bool _disposed;
    private long _valueCount;
    private long _streamValueCount;
    private long _entityCount;
    private long _eventCount;
    private MessageType _messageType;
    private bool _shouldRetry404 = true;
    private bool _nonAcceptedSuccessWarned;
    private EndpointResponse _cachedResponse;
    private Guid? _cachedResponseBodyId;
    private BodyRetryState _metadataRetryState;
    private BodyRetryState _dataRetryState;

    // Cleared on a give-up and set again on any 2xx, so an endpoint that answers 500 to everything costs at most one body.
    private bool _giveUpArmed = true;
    private bool _giveUpHeldLogged;

    #endregion

    #region Constructors

    /// <summary>
    /// Creates a new instance of the <see cref="OmfWriter"/> class.
    /// </summary>
    /// <param name="writerConfiguration"><see cref="IEndpointConfiguration"/> configuration instance.</param>
    /// <param name="logger">System <see cref="ILogger"/> logger instance.</param>
    /// <param name="serializer"><see cref="ISerializer"/> instance.</param>
    /// <param name="compressor"><see cref="ICompressor"/> instance.</param>
    /// <param name="dataProtector"><see cref="IEdgeDataProtector"/> instance.</param>
    /// <param name="bufferingConfiguration"><see cref="IBufferingConfiguration"/> instance.</param>
    /// <param name="applicationManifest"><see cref="IApplicationManifest"/> instance.</param>
    /// <param name="bufferFilesPath">Full path to directory where buffer files should be stored.</param>
    /// <param name="debugLogsPath">Full path to directory where egress debug logs should be stored.</param>
    /// <param name="writerType">Type of the OMF writer instance (Data or Health).</param>
    /// <param name="inErrorStatusCallback">Will send true if endpoint in error, false if OK.</param>
    /// <param name="edgeEventProvider">Optional <see cref="IEdgeEventProvider"/> instance.</param>
    /// <param name="awaitableCoordinator">Optional coordinator that receives attempts and dispositions for bodies with a serialized message ID.</param>
    /// <param name="retryOptions">
    /// Optional limits for giving up on a body that keeps getting an answer that may be caused by its content;
    /// <see cref="OmfWriterRetryOptions.Default"/> when null.
    /// </param>
    public OmfWriter(
        IEndpointConfiguration writerConfiguration,
        ILogger logger,
        ISerializer serializer,
        ICompressor compressor,
        IEdgeDataProtector dataProtector,
        IBufferingConfiguration bufferingConfiguration,
        IApplicationManifest applicationManifest,
        string bufferFilesPath,
        string debugLogsPath,
        OmfWriterType writerType,
        Action<bool> inErrorStatusCallback,
        IEdgeEventProvider edgeEventProvider = null,
        OmfAwaitableCoordinator awaitableCoordinator = null,
        OmfWriterRetryOptions retryOptions = null)
    {
        ThrowHelper.ThrowIfArgumentNull(writerConfiguration, nameof(writerConfiguration));
        ThrowHelper.ThrowIfArgumentNull(logger, nameof(logger));
        ThrowHelper.ThrowIfArgumentNull(serializer, nameof(serializer));
        ThrowHelper.ThrowIfArgumentNull(dataProtector, nameof(dataProtector));
        ThrowHelper.ThrowIfArgumentNull(bufferingConfiguration, nameof(bufferingConfiguration));
        ThrowHelper.ThrowIfArgumentNullEmptyOrWhiteSpace(bufferFilesPath, nameof(bufferFilesPath));

        Id = writerConfiguration.Id;
        _configuration = writerConfiguration;
        _logger = logger;
        _serializer = serializer;
        _compressor = compressor;

        if (inErrorStatusCallback != null)
        {
            _statusUpdateCallback = inErrorStatusCallback;
        }

        _client = new OmfByteHttpClient(
            writerConfiguration,
            dataProtector,
            applicationManifest,
            logger,
            compressor,
            serializer.Format,
            debugLogsPath,
            edgeEventProvider);

        _writerType = writerType;
        _writerCts = new CancellationTokenSource();
        _awaitableCoordinator = awaitableCoordinator;
        _retryOptions = retryOptions ?? OmfWriterRetryOptions.Default;

        if (bufferingConfiguration.EnablePersistentBuffering)
        {
            var targetIdentifier = _client.Uri.ToString();

            var maxBufferFiles = bufferingConfiguration.MaxBufferSizeMB / MaxBufferFileSizeMb;
            if (maxBufferFiles < 1)
            {
                maxBufferFiles = 1;
            }

            _persistentMetadataQueue = new PersistentOmfMessageQueue(
                targetIdentifier,
                _metadataFileQueue = new FileQueue(bufferFilesPath, MetadataBufferFilePrefix, _configuration.Id, MaxBufferFileSizeMb, MaxMetadataFilesCount, logger),
                logger);

            _persistentDataQueue = new PersistentOmfMessageQueue(
                targetIdentifier,
                _dataFileQueue = new FileQueue(bufferFilesPath, DataBufferFilePrefix, _configuration.Id, MaxBufferFileSizeMb, maxBufferFiles, logger, edgeEventProvider),
                logger);
        }

        _metadataQueue = new BackedUpOmfMessageQueue(DefaultVolatileMemorySizeMb, DefaultMessageExpirationTime, _persistentMetadataQueue, logger);
        _dataQueue = new BackedUpOmfMessageQueue(GetDataQueueVolatileMemorySize(bufferingConfiguration, writerType), DefaultMessageExpirationTime, _persistentDataQueue, logger);

        SubscribeToQueueReports();
        _bufferConsumerTask = Task.Run(BufferedOmfMessageHandlerAsync);
    }

    #endregion

    #region Properties

    public string Id { get; }

    /// <inheritdoc/>
    public Uri TargetUri => SanitizeTargetUri(_client.Uri);

    /// <summary>
    /// Gets the number of HTTP attempts made so far for the body at the head of the data queue, or 0 when none is in progress.
    /// </summary>
    internal int DataBodyAttempts => _dataRetryState?.Attempts ?? 0;

    /// <summary>
    /// Removes user info, query string and fragment, so acceptance results never expose credentials or tokens from the endpoint URL.
    /// </summary>
    /// <param name="uri">The endpoint URL.</param>
    /// <returns>The URL without user info, query string and fragment, or <paramref name="uri"/> if it isn't absolute.</returns>
    internal static Uri SanitizeTargetUri(Uri uri)
    {
        if (uri is not { IsAbsoluteUri: true }
            || (uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0))
        {
            return uri;
        }

        return new UriBuilder(uri) { UserName = string.Empty, Password = string.Empty, Query = string.Empty, Fragment = string.Empty }.Uri;
    }

    private bool EndpointInError
    {
        get
        {
            return _endpointInError;
        }

        set
        {
            _statusUpdateCallback(value);
            _endpointInError = value;
        }
    }

    #endregion

    #region IOmfWriter

    public long GetAndResetEgressedValuesCounter()
    {
        return Interlocked.Exchange(ref _valueCount, 0);
    }

    /// <inheritdoc/>
    public OmfResourceCounts GetAndResetEgressedResourceCounters()
    {
        return new OmfResourceCounts(
            Interlocked.Exchange(ref _streamValueCount, 0),
            Interlocked.Exchange(ref _entityCount, 0),
            Interlocked.Exchange(ref _eventCount, 0));
    }

    public void UpdateConfiguration(IEndpointConfiguration configuration)
    {
        if (configuration == null)
        {
            return;
        }

        if (!_configuration.Id.Equals(configuration.Id, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Updated writer configuration must have the same ID.");
        }

        _configuration = configuration;
        (_client as OmfByteHttpClient)?.UpdateConfiguration(configuration);

        _logger.LogInformation(@"OMF {WriterType} Endpoint configuration has been updated: {Endpoint}", _writerType, configuration.ToString());
    }

    /// <inheritdoc/>
    public void SendMessage(ISerializedOmfMessage serializedMessage)
    {
        ThrowHelper.ThrowIfArgumentNull(serializedMessage, nameof(serializedMessage));

        if (IsMetadataMessage(serializedMessage.MessageType))
        {
            _metadataQueue.Enqueue(serializedMessage);
        }
        else
        {
            _dataQueue.Enqueue(serializedMessage);
        }
    }

    public void UpdateBufferSize(int newMaxBufferSizeMB)
    {
        int maxQueueFiles = newMaxBufferSizeMB / MaxBufferFileSizeMb;
        if (maxQueueFiles < 1)
        {
            maxQueueFiles = 1;
        }

        _dataFileQueue?.UpdateMaxQueueFiles(maxQueueFiles);
    }

    /// <inheritdoc/>
    public void DeleteBuffers()
    {
        _dataQueue.Clear();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    #endregion

    #region Protected Methods

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        if (disposing)
        {
            _statusUpdateCallback = obj => { };
            UnsubscribeFromQueueReports();
            _writerCts.Cancel();

            if (_bufferConsumerTask != null)
            {
                try
                {
                    _bufferConsumerTask?.GetAwaiter().GetResult();
                }
                catch (AggregateException ae)
                {
                    ae.Handle(ex => ex is TaskCanceledException);
                }
                finally
                {
                    _bufferConsumerTask.Dispose();
                }
            }

            _metadataQueue.Dispose();
            _dataQueue.Dispose();
            _client.Dispose();
            _writerCts.Dispose();

            _metadataFileQueue?.Dispose();
            _dataFileQueue?.Dispose();
            _persistentDataQueue?.Dispose();
            _persistentMetadataQueue?.Dispose();
        }

        _disposed = true;
    }

    #endregion

    #region Private Methods

    private static bool IsMetadataMessage(MessageType messageType) =>
        messageType == MessageType.Type || messageType == MessageType.Container || messageType == MessageType.Schema;

    private static int GetDataQueueVolatileMemorySize(IBufferingConfiguration bufferingConfiguration, OmfWriterType writerType)
    {
        if (!bufferingConfiguration.EnablePersistentBuffering)
        {
            var volatileMemorySizeMb = writerType == OmfWriterType.Health
                ? DefaultVolatileMemorySizeMb
                : bufferingConfiguration.MaxBufferSizeMB;

            return volatileMemorySizeMb;
        }

        return DefaultVolatileMemorySizeMb;
    }

    private bool IsRetryable404MessageType(MessageType messageType) =>
        _shouldRetry404 && (messageType == MessageType.Data || messageType == MessageType.StaticData || messageType == MessageType.DynamicData || messageType == MessageType.Instance);

    private bool RequiresRequeue(EndpointResponse response)
    {
        switch (response.ResponseStatus)
        {
            case ResponseStatusEnum.NotFound:
                if (IsRetryable404MessageType(_messageType))
                {
                    _cachedResponse = response;
                    _shouldRetry404 = false;
                    return true;
                }

                _shouldRetry404 = true;
                return false;
            case ResponseStatusEnum.DelayRequired:
            case ResponseStatusEnum.Fail:
                _shouldRetry404 = true;
                return true;
            default:
                _shouldRetry404 = true;
                return false;
        }
    }

    private async Task BufferedOmfMessageHandlerAsync()
    {
        try
        {
            while (!_writerCts.Token.IsCancellationRequested)
            {
                if (_metadataQueue.TryLease(out var lease))
                {
                    await ProcessMessageAsync(lease, _metadataQueue);
                }
                else if (_dataQueue.TryLease(out lease))
                {
                    await ProcessMessageAsync(lease, _dataQueue);
                }
                else
                {
                    await Task.Delay(BufferRetryInterval);
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("OMF message buffer consumer task stopped. Endpoint: {Endpoint}.", _client.Uri);
        }
    }

    private async Task ProcessMessageAsync(MessageLease<ISerializedOmfMessage> lease, BackedUpOmfMessageQueue queue)
    {
        var message = lease.Message;
        if (ShouldNotRetryFailed404Message(message))
        {
            HandleResponse(_cachedResponse, message);
            _messageType = message.MessageType;
            CompleteLease(lease, queue);
            ClearRetryState(queue);

            // Dropped without being sent. IORate still counts it (ItemCount), as it did before resource counts
            // existed, but the resource rates only count messages the endpoint accepted.
            Interlocked.Add(ref _valueCount, message.ItemCount);
            if (message.SerializedMessageId is { } id && id == _cachedResponseBodyId)
            {
                ReportDisposition(message, _cachedResponse);
            }
            else
            {
                ReportSkippedAfterNotFound(message);
            }

            return;
        }

        var retryState = GetRetryState(message, queue);
        EndpointResponse? finalResponse = null;
        try
        {
            finalResponse = await SendBufferedMessageAsync(message, retryState);
        }
        finally
        {
            if (finalResponse is null)
            {
                queue.Abandon(lease);
            }
        }

        if (finalResponse is not { } response)
        {
            return;
        }

        // Completing the lease also removes the body from the disk buffer, so a given-up body isn't replayed after a restart.
        CompleteLease(lease, queue);
        ClearRetryState(queue);
        Interlocked.Add(ref _valueCount, message.ItemCount);

        // Resource counters only reflect successful delivery. Counting here, once per processed message,
        // rather than in HandleResponse keeps retried attempts from being counted more than once.
        if (response.ResponseStatus == ResponseStatusEnum.Success)
        {
            AddEgressedResourceCounts(message.ResourceCounts);
        }

        if (retryState.GaveUp)
        {
            ReportGivenUp(message, retryState);
        }
        else
        {
            ReportDisposition(message, response);
        }
    }

    /// <summary>
    /// Gets the retry state of the body leased from <paramref name="queue"/>, keeping the counts from earlier leases of
    /// the same body so they survive requeues.
    /// </summary>
    /// <param name="message">The leased body.</param>
    /// <param name="queue">The queue the body was leased from.</param>
    /// <returns>The body's retry state.</returns>
    private BodyRetryState GetRetryState(ISerializedOmfMessage message, BackedUpOmfMessageQueue queue)
    {
        ref var state = ref ReferenceEquals(queue, _metadataQueue) ? ref _metadataRetryState : ref _dataRetryState;
        if (state is null || !state.Matches(message))
        {
            state = new BodyRetryState(message);
        }

        return state;
    }

    private void ClearRetryState(BackedUpOmfMessageQueue queue)
    {
        if (ReferenceEquals(queue, _metadataQueue))
        {
            _metadataRetryState = null;
        }
        else
        {
            _dataRetryState = null;
        }
    }

    /// <summary>
    /// Gets whether the response may be caused by the body's content rather than by the endpoint being down or busy.
    /// Only these responses count toward giving up on a body.
    /// </summary>
    /// <param name="response">The endpoint response.</param>
    /// <returns><c>true</c> for a retryable 500 Internal Server Error; otherwise <c>false</c>.</returns>
    private static bool IsContentSuspect(EndpointResponse response) =>
        response.ResponseStatus == ResponseStatusEnum.Fail && response.StatusCode == HttpStatusCode.InternalServerError;

    /// <summary>
    /// Records one HTTP attempt on the current body's retry state and decides whether to give up on the body.
    /// </summary>
    /// <remarks>
    /// After a give-up, the writer doesn't give up on another body until the endpoint returns a 2xx for any body. A body
    /// with bad content is still dropped, but an endpoint that answers 500 to everything can't drain the buffer one body
    /// at a time.
    /// </remarks>
    /// <param name="state">The body's retry state.</param>
    /// <param name="response">The endpoint response.</param>
    private void RecordAttemptOnRetryState(BodyRetryState state, EndpointResponse response)
    {
        var now = _retryOptions.TimeProvider.GetUtcNow();
        state.Attempts++;
        state.LastStatusCode = response.StatusCode;

        if (response.ResponseStatus == ResponseStatusEnum.Success)
        {
            _giveUpArmed = true;
            _giveUpHeldLogged = false;
            return;
        }

        if (!IsContentSuspect(response))
        {
            return;
        }

        state.SuspectAttempts++;
        state.FirstSuspectAtUtc ??= now;
        if (!_retryOptions.GiveUpEnabled
            || state.SuspectAttempts < _retryOptions.GiveUpAttempts
            || now - state.FirstSuspectAtUtc.Value < _retryOptions.GiveUpDuration)
        {
            return;
        }

        if (!_giveUpArmed)
        {
            if (!_giveUpHeldLogged)
            {
                _giveUpHeldLogged = true;
                _logger.LogWarning(
                    GiveUpHeldMessage,
                    OmfByteHttpClient.GetOmfMessageType(state.MessageType).ToString().ToUpperInvariant(),
                    _client.Uri,
                    state.Attempts);
            }

            return;
        }

        state.GaveUp = true;
        _giveUpArmed = false;
        _logger.LogError(
            BodyGivenUpMessage,
            OmfByteHttpClient.GetOmfMessageType(state.MessageType).ToString().ToUpperInvariant(),
            state.BodySizeBytes,
            _client.Uri,
            state.Attempts,
            state.SuspectAttempts,
            (int?)response.StatusCode,
            state.FirstSuspectAtUtc.Value);
    }

    private void CompleteLease(MessageLease<ISerializedOmfMessage> lease, BackedUpOmfMessageQueue queue)
    {
        if (!queue.Complete(lease))
        {
            _logger.LogWarning(LeasedMessageDiscardedMessage, OmfByteHttpClient.GetOmfMessageType(lease.Message.MessageType).ToString().ToUpperInvariant(), _client.Uri);
        }
    }

    private void AddEgressedResourceCounts(OmfResourceCounts resourceCounts)
    {
        if (resourceCounts.IsEmpty)
        {
            return;
        }

        Interlocked.Add(ref _streamValueCount, resourceCounts.StreamValues);
        Interlocked.Add(ref _entityCount, resourceCounts.Entities);
        Interlocked.Add(ref _eventCount, resourceCounts.Events);
    }

    /// <summary>
    /// Sends a buffered body, retrying failures and endpoint-requested delays.
    /// </summary>
    /// <param name="serializedMessage">The body to send.</param>
    /// <param name="retryState">The body's retry state, which records each attempt and whether the writer gave up.</param>
    /// <returns>The response that decided the body's final state, or <c>null</c> when the body stays queued for another attempt.</returns>
    private async Task<EndpointResponse?> SendBufferedMessageAsync(ISerializedOmfMessage serializedMessage, BodyRetryState retryState)
    {
        _messageType = serializedMessage.MessageType;

        var body = serializedMessage.MessageBody;
        var messageAction = serializedMessage.MessageAction;
        var omfVersion = serializedMessage.OmfVersion;
        var retryDelays = Backoff.DecorrelatedJitterBackoffV2(_retryFirstDelay, fastFirst: false, retryCount: MaxBackoffRetryCount)
            .Select(s => TimeSpan.FromTicks(Math.Min(s.Ticks, _maxRetryDelay.Ticks)));

        var defaultRetryPolicy = Policy.HandleResult<EndpointResponse>(r => r.ResponseStatus == ResponseStatusEnum.Fail && !retryState.GaveUp)
            .WaitAndRetryAsync(retryDelays);
        var endpointRequestedRetryPolicy = Policy.HandleResult<EndpointResponse>(r => r.ResponseStatus == ResponseStatusEnum.DelayRequired).WaitAndRetryAsync(MaxBackoffRetryCount,
            (x, endpointResponseDelegate, z) => endpointResponseDelegate.Result.Delay, async (x, y, z, a) => { await Task.CompletedTask; });
        var policy = defaultRetryPolicy.WrapAsync(endpointRequestedRetryPolicy);

        if (!_writerCts.IsCancellationRequested)
        {
            try
            {
                var response = await policy.ExecuteAsync(
                    ct => SendMessageAndProcessResponseAsync(_messageType, body, serializedMessage, retryState, messageAction, omfVersion, ct),
                    _writerCts.Token);
                if (retryState.GaveUp)
                {
                    _shouldRetry404 = true;
                    return response;
                }

                if (!RequiresRequeue(response))
                {
                    return response;
                }

                if (response.ResponseStatus == ResponseStatusEnum.NotFound)
                {
                    _cachedResponseBodyId = serializedMessage.SerializedMessageId;
                }

                return null;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        return null;
    }

    private bool ShouldNotRetryFailed404Message(ISerializedOmfMessage serializedMessage)
    {
        //// This checks whether we have sent Type, Container or Schema to the endpoint after 404 received for a data message.
        //// When no type/container/schema message was sent before this there is no reason to retry the send operation.
        return !_shouldRetry404
               && !IsMetadataMessage(_messageType)
               && !IsMetadataMessage(serializedMessage.MessageType);
    }

    private async Task<EndpointResponse> SendMessageAndProcessResponseAsync(
        MessageType messageType,
        byte[] messageBody,
        ISerializedOmfMessage serializedMessage,
        BodyRetryState retryState,
        MessageAction messageAction,
        OmfVersion omfVersion,
        CancellationToken cancellationToken)
    {
        var readReceipt = serializedMessage.SerializedMessageId is { } serializedMessageId
            && _awaitableCoordinator?.IsDeliveryPending(serializedMessageId, Id) == true;
        var response = await _client.SendMessageAsync(messageType, messageBody, messageAction, omfVersion, serializedMessage.PartitionKey, readReceipt, cancellationToken);
        HandleResponse(response, serializedMessage, true);
        RecordAttemptOnRetryState(retryState, response);
        ReportAttempt(serializedMessage, response, retryState);
        return response;
    }

    /// <summary>
    /// Checks the response given by the endpoint and returns whether the message sent needs to be requeued.
    /// </summary>
    /// <param name="response">Response given by the endpoint.</param>
    /// <param name="serializedMessage">Message sent to the endpoint.</param>
    /// <param name="buffered">Whether the message was buffered.</param>
    private void HandleResponse(EndpointResponse response, ISerializedOmfMessage serializedMessage, bool buffered = false)
    {
        switch (response.ResponseStatus)
        {
            case ResponseStatusEnum.Conflict:
            case ResponseStatusEnum.BadRequest:
            case ResponseStatusEnum.InternalServerError:
            case ResponseStatusEnum.NotImplemented:
            case ResponseStatusEnum.Forbidden:
            case ResponseStatusEnum.ContentRejected:
                PrintNoRepeatErrorMessage(response.ResponseStatus, serializedMessage, response.Message);
                break;
            case ResponseStatusEnum.NotFound:
                if (IsMetadataMessage(_messageType))
                {
                    PrintNoRepeatErrorMessage(response.ResponseStatus, serializedMessage, response.Message);
                    break;
                }

                if (!_shouldRetry404)
                {
                    PrintNoRepeatErrorMessage(response.ResponseStatus, serializedMessage, response.Message);
                    _shouldRetry404 = true;
                }

                break;
            case ResponseStatusEnum.Fail:
                PrintConnectionErrorMessage(serializedMessage.MessageType, response.Message, buffered);
                break;
            case ResponseStatusEnum.DelayRequired:
                PrintConnectionErrorMessage(serializedMessage.MessageType, response.Message, buffered);
                break;
            case ResponseStatusEnum.Success:
                PrintSuccessResponseMessage(response.Message);
                break;
            default: // impossible
                return;
        }
    }

    private void PrintSuccessResponseMessage(string responseMessage)
    {
        if (!_firstStatusSent)
        {
            EndpointInError = false;
            _firstStatusSent = true;
        }

        if (EndpointInError)
        {
            EndpointInError = false;
            _logger.LogInformation(EndpointErrorClearedMessage, _client.Uri);
        }

        _logger.LogTrace("{ResponseMessage}", responseMessage);
    }

    /// <summary>
    /// Logs messages for non-retryable endpoint responses.
    /// </summary>
    /// <param name="responseStatus">The status enum for the response.</param>
    /// <param name="sentMessage">The message sent to the endpoint.</param>
    /// <param name="receivedMessage">The response message content.</param>
    private void PrintNoRepeatErrorMessage(ResponseStatusEnum responseStatus, ISerializedOmfMessage sentMessage, string receivedMessage)
    {
        var logMessage = responseStatus switch
        {
            ResponseStatusEnum.BadRequest => string.Format(CultureInfo.InvariantCulture, BadRequestLogMessage, _client.Uri),
            ResponseStatusEnum.Conflict => string.Format(CultureInfo.InvariantCulture, ConflictRequestLogMessage, _client.Uri),
            ResponseStatusEnum.InternalServerError => string.Format(CultureInfo.InvariantCulture, InternalServerErrorLogMessage, _client.Uri),
            ResponseStatusEnum.NotImplemented => string.Format(CultureInfo.InvariantCulture, NotImplementedLogMessage, _client.Uri),
            ResponseStatusEnum.Forbidden => string.Format(CultureInfo.InvariantCulture, ForbiddenErrorLogMessage, _client.Uri),
            ResponseStatusEnum.NotFound => string.Format(CultureInfo.InvariantCulture, NotFoundErrorLogMessage, _client.Uri),
            ResponseStatusEnum.ContentRejected => string.Format(CultureInfo.InvariantCulture, ContentRejectedLogMessage, _client.Uri),
            _ => string.Format(CultureInfo.InvariantCulture, GenericErrorRequestMessage, _client.Uri),
        };

        _logger.LogError("{NotRetryableError}", logMessage);

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            // If we expect the endpoint to send a useful message, we can log the message too.
            object sentOmfMessageBody = string.Empty;
            try
            {
                sentOmfMessageBody = GetOmfMessageText(sentMessage.MessageBody);
            }
            catch (Exception)
            {
                // This is really bad if this happens. This is here because we create bad messages in unit tests.
                _logger.LogError("Could not deserialize sent message.");
            }

            _logger.LogDebug(SentMessageDebugMessage, sentOmfMessageBody);
            _logger.LogDebug("The response that was received from the endpoint: {ReceivedMessage}", receivedMessage);
        }
    }

    private void PrintConnectionErrorMessage(MessageType type, string message, bool buffered)
    {
        if (!buffered)
        {
            _logger.LogError("Error sending {MessageType} message to the endpoint {Endpoint}: {Message}", OmfByteHttpClient.GetOmfMessageType(type).ToString().ToUpperInvariant(), _client.Uri, message);
        }
        else if (!EndpointInError)
        {
            // Only send once (!EndpointInError). Don't want to spam users with the same error if the message will be sent eventually
            _logger.LogError("Error sending {MessageType} message to endpoint {Endpoint}. Sending this data will be retried. Error: {Message}", OmfByteHttpClient.GetOmfMessageType(type).ToString().ToUpperInvariant(), _client.Uri, message);
        }

        if (!EndpointInError || !_firstStatusSent)
        {
            _firstStatusSent = true;
            _logger.LogError(EndpointInErrorMessage, _client.Uri);
            EndpointInError = true;
        }
    }

    private object GetOmfMessageText(byte[] omfMessageSent)
    {
        return _serializer.Deserialize(_compressor?.Decompress(omfMessageSent) ?? omfMessageSent);
    }

    /// <summary>
    /// Reports a retryable HTTP attempt for a body with a serialized message ID, unless the writer just gave up on the body.
    /// </summary>
    /// <param name="message">The body that was sent.</param>
    /// <param name="response">The endpoint response.</param>
    /// <param name="retryState">The body's retry state.</param>
    private void ReportAttempt(ISerializedOmfMessage message, EndpointResponse response, BodyRetryState retryState)
    {
        if (_awaitableCoordinator is null || message.SerializedMessageId is not { } serializedMessageId
            || response.ResponseStatus is not (ResponseStatusEnum.Fail or ResponseStatusEnum.DelayRequired)
            || retryState.GaveUp)
        {
            return;
        }

        _awaitableCoordinator.RecordAttempt(serializedMessageId, Id, response.StatusCode, new OmfOutcomeReason(OmfReasonCode.Retrying, response.Message));
    }

    /// <summary>
    /// Reports a body the writer gave up on as rejected with <see cref="OmfReasonCode.RetriesExhausted"/>.
    /// </summary>
    /// <param name="message">The given-up body.</param>
    /// <param name="retryState">The body's retry state.</param>
    private void ReportGivenUp(ISerializedOmfMessage message, BodyRetryState retryState)
    {
        if (_awaitableCoordinator is null || message.SerializedMessageId is not { } serializedMessageId)
        {
            return;
        }

        var reason = new OmfOutcomeReason(
            OmfReasonCode.RetriesExhausted,
            string.Create(
                CultureInfo.InvariantCulture,
                $"Gave up after {retryState.Attempts} attempts. {retryState.SuspectAttempts} of them returned {(int?)retryState.LastStatusCode}, a status that may be caused by the body's content, the first at {retryState.FirstSuspectAtUtc:O}."));
        _awaitableCoordinator.RecordDisposition(serializedMessageId, Id, OmfDeliveryState.Rejected, retryState.LastStatusCode, reason);
    }

    /// <summary>
    /// Reports the final state of a dequeued body with a serialized message ID: accepted only for an exact 202.
    /// </summary>
    /// <param name="message">The dequeued body.</param>
    /// <param name="response">The response that decided the dequeue.</param>
    private void ReportDisposition(ISerializedOmfMessage message, EndpointResponse response)
    {
        if (_awaitableCoordinator is null || message.SerializedMessageId is not { } serializedMessageId)
        {
            return;
        }

        if (response.ResponseStatus != ResponseStatusEnum.Success)
        {
            _awaitableCoordinator.RecordDisposition(
                serializedMessageId, Id, OmfDeliveryState.Rejected, response.StatusCode, new OmfOutcomeReason(OmfReasonCode.RejectedByEndpoint, response.Message));
        }
        else if (response.StatusCode == HttpStatusCode.Accepted)
        {
            _awaitableCoordinator.RecordDisposition(serializedMessageId, Id, OmfDeliveryState.Accepted, response.StatusCode, null, response.Receipt);
        }
        else
        {
            if (!_nonAcceptedSuccessWarned)
            {
                _nonAcceptedSuccessWarned = true;
                _logger.LogWarning(
                    "Endpoint {Endpoint} returned {StatusCode} instead of 202 Accepted. Data was delivered, but awaitable scopes that include this endpoint are reported as rejected with NonAcceptedSuccess. This warning is logged once per endpoint.",
                    TargetUri,
                    (int?)response.StatusCode);
            }

            var reason = new OmfOutcomeReason(
                OmfReasonCode.NonAcceptedSuccess,
                string.Create(CultureInfo.InvariantCulture, $"The endpoint returned {(int?)response.StatusCode} instead of 202 Accepted."));
            _awaitableCoordinator.RecordDisposition(serializedMessageId, Id, OmfDeliveryState.Rejected, response.StatusCode, reason, response.Receipt);
        }
    }

    /// <summary>
    /// Reports a body the writer dequeued without sending, because an earlier data body got 404 and no type or container was sent since.
    /// </summary>
    /// <param name="message">The skipped body.</param>
    private void ReportSkippedAfterNotFound(ISerializedOmfMessage message)
    {
        if (_awaitableCoordinator is null || message.SerializedMessageId is not { } serializedMessageId)
        {
            return;
        }

        _awaitableCoordinator.RecordDisposition(
            serializedMessageId,
            Id,
            OmfDeliveryState.Discarded,
            null,
            new OmfOutcomeReason(OmfReasonCode.SkippedAfterNotFound, "An earlier data body got 404 Not Found and no type or container was sent since, so this body wasn't sent."));
    }

    /// <summary>
    /// Subscribes to the reports both queues raise for bodies with a serialized message ID when a coordinator is set.
    /// </summary>
    private void SubscribeToQueueReports()
    {
        if (_awaitableCoordinator is null)
        {
            return;
        }

        foreach (var queue in new[] { _metadataQueue, _dataQueue })
        {
            queue.SerializedBodiesDiscarded += OnSerializedBodiesDiscarded;
        }

        foreach (var persistentQueue in new[] { _persistentMetadataQueue, _persistentDataQueue })
        {
            if (persistentQueue is not null)
            {
                persistentQueue.SerializedBodiesDiscarded += OnSerializedBodiesDiscarded;
                persistentQueue.SerializedBodyWriteFailed += OnSerializedBodyWriteFailed;
            }
        }
    }

    /// <summary>
    /// Stops reporting before the queues are disposed, so shutdown and removal don't report losses.
    /// </summary>
    private void UnsubscribeFromQueueReports()
    {
        if (_awaitableCoordinator is null)
        {
            return;
        }

        foreach (var queue in new[] { _metadataQueue, _dataQueue })
        {
            queue.SerializedBodiesDiscarded -= OnSerializedBodiesDiscarded;
        }

        foreach (var persistentQueue in new[] { _persistentMetadataQueue, _persistentDataQueue })
        {
            if (persistentQueue is not null)
            {
                persistentQueue.SerializedBodiesDiscarded -= OnSerializedBodiesDiscarded;
                persistentQueue.SerializedBodyWriteFailed -= OnSerializedBodyWriteFailed;
            }
        }
    }

    /// <summary>
    /// Reports bodies a queue lost as discarded for this endpoint.
    /// </summary>
    /// <param name="sender">The queue.</param>
    /// <param name="e">The lost bodies and the reason.</param>
    private void OnSerializedBodiesDiscarded(object sender, SerializedBodiesEventArgs e)
    {
        var reason = new OmfOutcomeReason(e.Reason, e.Reason switch
        {
            OmfReasonCode.BufferFull => "A buffer limit evicted the body.",
            OmfReasonCode.CorruptRecord => "The body's buffer record couldn't be read.",
            OmfReasonCode.EnqueueFailed => "The body couldn't be added to the disk buffer.",
            _ => "The endpoint's buffers were deleted.",
        });

        foreach (var serializedMessageId in e.SerializedMessageIds)
        {
            _awaitableCoordinator.RecordDisposition(serializedMessageId, Id, OmfDeliveryState.Discarded, null, reason);
        }
    }

    /// <summary>
    /// Reports a failed disk write as the delivery's current state. The queue keeps the body, so the delivery stays pending.
    /// </summary>
    /// <param name="sender">The queue.</param>
    /// <param name="e">The bodies and the reason.</param>
    private void OnSerializedBodyWriteFailed(object sender, SerializedBodiesEventArgs e)
    {
        var reason = new OmfOutcomeReason(e.Reason, "Writing the body to the disk buffer failed. It's written on a later flush.");
        foreach (var serializedMessageId in e.SerializedMessageIds)
        {
            _awaitableCoordinator.RecordAttempt(serializedMessageId, Id, null, reason);
        }
    }

    #endregion

    /// <summary>
    /// Tracks the HTTP attempts for the body at the head of one queue, across requeues of the same body.
    /// </summary>
    private sealed class BodyRetryState
    {
        private readonly ISerializedOmfMessage _message;

        public BodyRetryState(ISerializedOmfMessage message)
        {
            _message = message;
            MessageType = message.MessageType;
            BodySizeBytes = message.MessageBody?.Length ?? 0;
        }

        public MessageType MessageType { get; }

        public int BodySizeBytes { get; }

        public int Attempts { get; set; }

        public int SuspectAttempts { get; set; }

        public DateTimeOffset? FirstSuspectAtUtc { get; set; }

        public HttpStatusCode? LastStatusCode { get; set; }

        public bool GaveUp { get; set; }

        public bool Matches(ISerializedOmfMessage message) =>
            ReferenceEquals(_message, message) || (_message.SerializedMessageId is { } id && id == message.SerializedMessageId);
    }
}
