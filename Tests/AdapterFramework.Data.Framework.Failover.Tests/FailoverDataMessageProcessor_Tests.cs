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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Moq;
using AdapterFramework.Data.DataModel;
using AdapterFramework.Data.Framework.Abstractions.Buffering;
using AdapterFramework.Data.Framework.Abstractions.Configuration;
using AdapterFramework.Data.Framework.Abstractions.Constants;
using AdapterFramework.Data.Framework.Abstractions.DataFlow;
using AdapterFramework.Data.Framework.Abstractions.Failover;
using AdapterFramework.Data.Framework.Abstractions.Messages;
using AdapterFramework.Data.Framework.Abstractions.MessageProcessing.Awaitable;
using AdapterFramework.Data.Framework.Buffering;
using AdapterFramework.Data.Framework.Failover.Messages;
using AdapterFramework.Data.Framework.Messages;
using AdapterFramework.Data.Framework.Messages.Awaitable;
using AdapterFramework.Data.Framework.PersistentQueue.Interfaces;
using AdapterFramework.Data.Framework.PersistentQueue.Queue;
using AdapterFramework.Data.Framework.Tests.Helper;
using Xunit;

namespace AdapterFramework.Data.Framework.Failover.Tests;

public class FailoverDataMessageProcessor_Tests : IDisposable
{
    private const int ProcessOmfMessageTimeout = 500;
    private const string FailoverTestsDirectory = "FailoverUnitTests";
    private readonly List<ISerializedOmfMessage> _sentMessages = new List<ISerializedOmfMessage>();
    private readonly string _commonApplicationDataPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        EdgeSystemConstants.AdapterFrameworkDirectoryName,
        FailoverTestsDirectory);

    private bool _disposed;

    [Fact]
    public void FailoverDataMessageProcessor_HotMode_PreservesRangeDeleteMetadata()
    {
        var endpoint = GetMockOmfDataEndpointManager();
        using var processor = new FailoverDataMessageProcessor(new Mock<ILogger>().Object,
            GetMockConfigurationProvider("RangeDeleteMetadata").Object, endpoint.Object);
        processor.Initialize();
        processor.UpdateMode(FailoverMode.Hot);
        processor.UpdateState(FailoverRole.Secondary, default);
        var message = new AdapterFramework.Data.Framework.Messages.SerializedOmfMessage(
            MessageType.Instance, System.Text.Encoding.UTF8.GetBytes("{\"streamingdata\":[]}"),
            MessageAction.Delete, 0, OmfVersion.Omf20, PartitionKey.Key7);
        processor.ProcessOmfMessage(message);
        Assert.Empty(_sentMessages);

        processor.UpdateState(FailoverRole.Primary, default);
        Assert.True(SpinWait.SpinUntil(() => _sentMessages.Count == 1, 1500));
        var restored = Assert.Single(_sentMessages);
        Assert.Equal(message.MessageBody, restored.MessageBody);
        Assert.Equal(MessageAction.Delete, restored.MessageAction);
        Assert.Equal(OmfVersion.Omf20, restored.OmfVersion);
        Assert.Equal(PartitionKey.Key7, restored.PartitionKey);
        Assert.Equal(0, restored.ItemCount);
        processor.UpdateMode(FailoverMode.NotConfigured);
    }

    [Fact]
    public async Task FailoverDataMessageProcessor_HotMode_ProcessOmfMessage_WakesIdleConsumer()
    {
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var endpoint = new Mock<IOmfDataEndpointManager>();
        endpoint.Setup(x => x.SendMessage(It.IsAny<ISerializedOmfMessage>())).Callback(() => sent.TrySetResult());
        using var processor = new FailoverDataMessageProcessor(new Mock<ILogger>().Object,
            GetMockConfigurationProvider("WakesIdleConsumer").Object, endpoint.Object);
        processor.Initialize();
        processor.UpdateMode(FailoverMode.Hot);
        processor.UpdateState(FailoverRole.Primary, default);

        Assert.True(SpinWait.SpinUntil(() => processor.IsWaitingForMessage, 5000));

        processor.ProcessOmfMessage(new AdapterFramework.Data.Framework.Messages.SerializedOmfMessage(
            MessageType.Data, System.Text.Encoding.UTF8.GetBytes("[]"), MessageAction.Create, 1, OmfVersion.Omf12));

        await sent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        processor.UpdateMode(FailoverMode.NotConfigured);
    }

    [Fact]
    public void FailoverDataMessageProcessor_Initialize_Test()
    {
        var mockLogger = new Mock<ILogger>();
        var mockConfigurationProvider = GetMockConfigurationProvider("Initialize");
        var mockOmfDataEndpointManager = new Mock<IOmfDataEndpointManager>();
        var dataEndpointManagerInitialized = false;
        mockOmfDataEndpointManager.Setup(x => x.Initialize(It.IsAny<string>(), It.IsAny<string>())).Callback(() =>
        {
            dataEndpointManagerInitialized = true;
        });

        using var failoverDataMessageProcessor = new FailoverDataMessageProcessor(mockLogger.Object, mockConfigurationProvider.Object, mockOmfDataEndpointManager.Object);
        failoverDataMessageProcessor.Initialize();

        Assert.True(dataEndpointManagerInitialized);
    }

    [Fact]
    public void FailoverDataMessageProcessor_ProcessOmfMessage_MessageNull_Test()
    {
        var mockLogger = new Mock<ILogger>();
        var mockConfigurationProvider = GetMockConfigurationProvider("ProcessOmfMessage_MessageNull");
        var mockOmfDataEndpointManager = GetMockOmfDataEndpointManager();

        using var failoverDataMessageProcessor = new FailoverDataMessageProcessor(mockLogger.Object, mockConfigurationProvider.Object, mockOmfDataEndpointManager.Object);
        failoverDataMessageProcessor.Initialize();
        failoverDataMessageProcessor.ProcessOmfMessage(null);

        Assert.Equal(FailoverMode.NotConfigured, failoverDataMessageProcessor.CurrentFailoverMode);
        Assert.Equal(FailoverRole.Secondary, failoverDataMessageProcessor.CurrentFailoverRole);
        Assert.Empty(_sentMessages);
    }

    [Theory]
    [InlineData(FailoverRole.Primary, FailoverRole.Secondary)]
    [InlineData(FailoverRole.Secondary, FailoverRole.Primary)]
    public void FailoverDataMessageProcessor_ProcessOmfMessage_NoneMode_RoleChange_Test(FailoverRole firstRole, FailoverRole secondRole)
    {
        var mockLogger = new Mock<ILogger>();
        var mockConfigurationProvider = GetMockConfigurationProvider("ProcessOmfMessage_NoneMode_RoleChange");
        var mockOmfDataEndpointManager = GetMockOmfDataEndpointManager();

        using var failoverDataMessageProcessor = new FailoverDataMessageProcessor(mockLogger.Object, mockConfigurationProvider.Object, mockOmfDataEndpointManager.Object);

        failoverDataMessageProcessor.Initialize();

        failoverDataMessageProcessor.UpdateState(firstRole, default);

        var messageToProcess = new FailoverSerializedOmfMessage(MessageType.Type, Array.Empty<byte>(), MessageAction.Default, 1);

        failoverDataMessageProcessor.ProcessOmfMessage(messageToProcess);

        Assert.Equal(FailoverMode.NotConfigured, failoverDataMessageProcessor.CurrentFailoverMode);
        Assert.Equal(firstRole, failoverDataMessageProcessor.CurrentFailoverRole);
        Assert.Single(_sentMessages);
        Assert.Equal(messageToProcess.MessageType, _sentMessages[0].MessageType);
        Assert.Equal(messageToProcess.ItemCount, _sentMessages[0].ItemCount);

        failoverDataMessageProcessor.UpdateState(secondRole, default);

        var secondMessageToProcess = new FailoverSerializedOmfMessage(MessageType.Data, Array.Empty<byte>(), MessageAction.Default, 2);

        failoverDataMessageProcessor.ProcessOmfMessage(secondMessageToProcess);

        Assert.Equal(FailoverMode.NotConfigured, failoverDataMessageProcessor.CurrentFailoverMode);
        Assert.Equal(secondRole, failoverDataMessageProcessor.CurrentFailoverRole);
        Assert.Equal(2, _sentMessages.Count);
        Assert.Equal(secondMessageToProcess.MessageType, _sentMessages[1].MessageType);
        Assert.Equal(secondMessageToProcess.ItemCount, _sentMessages[1].ItemCount);
    }

    [Fact]
    public void FailoverDataMessageProcessor_ProcessOmfMessage_HotMode_SecondaryToPrimary_Test()
    {
        var mockLogger = new Mock<ILogger>();
        var mockConfigurationProvider = GetMockConfigurationProvider("ProcessOmfMessage_HotMode_SecondaryToPrimary");
        var mockOmfDataEndpointManager = GetMockOmfDataEndpointManager();

        using var failoverDataMessageProcessor = new FailoverDataMessageProcessor(mockLogger.Object, mockConfigurationProvider.Object, mockOmfDataEndpointManager.Object);
        failoverDataMessageProcessor.Initialize();

        failoverDataMessageProcessor.UpdateMode(FailoverMode.Hot);

        failoverDataMessageProcessor.UpdateState(FailoverRole.Secondary, default);

        var messageToProcess = new FailoverSerializedOmfMessage(MessageType.Type, Array.Empty<byte>(), MessageAction.Default, 1);

        failoverDataMessageProcessor.ProcessOmfMessage(messageToProcess);

        Assert.Equal(FailoverMode.Hot, failoverDataMessageProcessor.CurrentFailoverMode);
        Assert.Equal(FailoverRole.Secondary, failoverDataMessageProcessor.CurrentFailoverRole);
        Assert.Empty(_sentMessages);

        failoverDataMessageProcessor.UpdateState(FailoverRole.Primary, default);

        var secondMessageToProcess = new FailoverSerializedOmfMessage(MessageType.Data, Array.Empty<byte>(), MessageAction.Default, 2);

        failoverDataMessageProcessor.ProcessOmfMessage(secondMessageToProcess);

        Assert.Equal(FailoverMode.Hot, failoverDataMessageProcessor.CurrentFailoverMode);
        Assert.Equal(FailoverRole.Primary, failoverDataMessageProcessor.CurrentFailoverRole);
        Assert.True(SpinWait.SpinUntil(() => _sentMessages.Count == 2, 1500));
        Assert.Equal(messageToProcess.MessageType, _sentMessages[0].MessageType);
        Assert.Equal(messageToProcess.ItemCount, _sentMessages[0].ItemCount);
        Assert.Equal(secondMessageToProcess.MessageType, _sentMessages[1].MessageType);
        Assert.Equal(secondMessageToProcess.ItemCount, _sentMessages[1].ItemCount);

        failoverDataMessageProcessor.UpdateMode(FailoverMode.NotConfigured);
    }

    /// <summary>
    /// Verifies that promotion from secondary to primary preserves OMF 2.0 schema metadata,
    /// both in memory and after a restart reads the persisted failover buffer.
    /// </summary>
    /// <param name="restart">Whether to restart the processor before promotion.</param>
    /// <param name="partitionKey">The schema routing key, or null for default routing.</param>
    [Theory]
    [InlineData(false, PartitionKey.Key1)]
    [InlineData(false, null)]
    [InlineData(true, PartitionKey.Key4)]
    [InlineData(true, null)]
    public void ProcessOmfMessage_WhenHotSchemaIsReplayed_PreservesProtocolAndPartition(bool restart, PartitionKey? partitionKey)
    {
        var sentMessages = new ConcurrentQueue<ISerializedOmfMessage>();
        var mockLogger = new Mock<ILogger>();
        var configurationProvider = GetMockConfigurationProvider(nameof(ProcessOmfMessage_WhenHotSchemaIsReplayed_PreservesProtocolAndPartition));
        var endpointManager = new Mock<IOmfDataEndpointManager>();
        endpointManager.Setup(x => x.SendMessage(It.IsAny<ISerializedOmfMessage>()))
            .Callback<ISerializedOmfMessage>(sentMessages.Enqueue);

        using var processor = new FailoverDataMessageProcessor(mockLogger.Object, configurationProvider.Object, endpointManager.Object);
        processor.Initialize();
        processor.UpdateMode(FailoverMode.Hot);

        var message = new SerializedOmfMessage(MessageType.Schema, new byte[] { 1, 2, 3 }, MessageAction.Create,
            3, OmfVersion.Omf20, partitionKey);
        var beforeProcess = DateTime.UtcNow;
        processor.ProcessOmfMessage(message);
        Assert.Empty(sentMessages);

        if (restart)
        {
            // Disposal moves the secondary's volatile messages to disk before closing the buffer.
            processor.Dispose();
        }

        using var replayProcessor = restart
            ? new FailoverDataMessageProcessor(mockLogger.Object, configurationProvider.Object, endpointManager.Object)
            : null;
        var activeProcessor = replayProcessor ?? processor;
        if (restart)
        {
            activeProcessor.Initialize();
            activeProcessor.UpdateMode(FailoverMode.Hot);
        }

        activeProcessor.UpdateState(FailoverRole.Primary, default);
        Assert.True(SpinWait.SpinUntil(() => !sentMessages.IsEmpty, 5000));
        // Stop the consumer before inspecting its final output.
        activeProcessor.UpdateState(FailoverRole.Secondary, default);

        var replayed = Assert.IsAssignableFrom<IFailoverSerializedOmfMessage>(Assert.Single(sentMessages));
        Assert.Equal(message.MessageType, replayed.MessageType);
        Assert.Equal(message.MessageBody, replayed.MessageBody);
        Assert.Equal(message.MessageAction, replayed.MessageAction);
        Assert.Equal(message.ItemCount, replayed.ItemCount);
        Assert.Equal(OmfVersion.Omf20, replayed.OmfVersion);
        Assert.Equal(partitionKey, replayed.PartitionKey);
        Assert.InRange(replayed.ProcessTimeTicks, beforeProcess.Ticks, DateTime.UtcNow.Ticks);
    }

    [Fact]
    public void FailoverDataMessageProcessor_ProcessOmfMessage_HotMode_PreservesOmfVersionAndPartitionKey()
    {
        var mockLogger = new Mock<ILogger>();
        var mockConfigurationProvider = GetMockConfigurationProvider("ProcessOmfMessage_HotMode_PreservesOmfVersionAndPartitionKey");
        var mockOmfDataEndpointManager = GetMockOmfDataEndpointManager();

        using var failoverDataMessageProcessor = new FailoverDataMessageProcessor(mockLogger.Object, mockConfigurationProvider.Object, mockOmfDataEndpointManager.Object);
        failoverDataMessageProcessor.Initialize();
        failoverDataMessageProcessor.UpdateMode(FailoverMode.Hot);
        failoverDataMessageProcessor.UpdateState(FailoverRole.Secondary, default);

        var messageToProcess = new SerializedOmfMessage(MessageType.Instance, new byte[] { 0x7b, 0x7d }, MessageAction.Update, 3, OmfVersion.Omf20, PartitionKey.Key5);
        failoverDataMessageProcessor.ProcessOmfMessage(messageToProcess);
        Assert.Empty(_sentMessages);

        failoverDataMessageProcessor.UpdateState(FailoverRole.Primary, default);

        Assert.True(SpinWait.SpinUntil(() => _sentMessages.Count == 1, 1500));
        Assert.Equal(MessageType.Instance, _sentMessages[0].MessageType);
        Assert.Equal(MessageAction.Update, _sentMessages[0].MessageAction);
        Assert.Equal(3, _sentMessages[0].ItemCount);
        Assert.Equal(OmfVersion.Omf20, _sentMessages[0].OmfVersion);
        Assert.Equal(PartitionKey.Key5, _sentMessages[0].PartitionKey);

        failoverDataMessageProcessor.UpdateMode(FailoverMode.NotConfigured);
    }

    /// <summary>Verifies every transition into Hot warns exactly once, with or without a coordinator.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UpdateMode_WhenEnteringHot_WarnsOncePerTransition(bool useCoordinator)
    {
        using var coordinator = new OmfAwaitableCoordinator();
        var logger = new Mock<ILogger>();
        var warnings = new List<string>();
        logger.Setup(x => x.Log(LogLevel.Warning, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception, string>>()))
            .Callback((LogLevel _, EventId _, object state, Exception _, object _) => warnings.Add(state.ToString()));
        using var processor = new FailoverDataMessageProcessor(logger.Object,
            GetMockConfigurationProvider(nameof(UpdateMode_WhenEnteringHot_WarnsOncePerTransition)).Object,
            GetMockOmfDataEndpointManager().Object, useCoordinator ? coordinator : null);
        processor.Initialize();
        processor.UpdateMode(FailoverMode.Warm);
        Assert.Empty(warnings);
        foreach (var nextMode in new[] { FailoverMode.Cold, FailoverMode.Warm, FailoverMode.NotConfigured })
        {
            var previousCount = warnings.Count;
            processor.UpdateMode(FailoverMode.Hot);
            Assert.Equal(previousCount + 1, warnings.Count);
            processor.UpdateMode(FailoverMode.Hot);
            Assert.Equal(previousCount + 1, warnings.Count);
            processor.UpdateMode(nextMode);
            Assert.Equal(previousCount + 1, warnings.Count);
        }

        Assert.All(warnings, warning =>
        {
            Assert.Contains("does not support awaitable scopes", warning);
            Assert.Contains("Existing scopes are discarded", warning);
            Assert.Contains("new scopes are rejected", warning);
            Assert.Contains("Unscoped delivery is unaffected", warning);
        });
    }

    /// <summary>Verifies Hot always rejects scopes, including repeated mode updates, while Warm remains supported.</summary>
    [Fact]
    public async Task FailoverDataMessageProcessor_UpdateMode_SetsCoordinatorFailoverMode()
    {
        using var coordinator = new OmfAwaitableCoordinator();
        coordinator.SetOmfVersion(OmfVersion.Omf20);
        using var failoverDataMessageProcessor = new FailoverDataMessageProcessor(
            new Mock<ILogger>().Object,
            GetMockConfigurationProvider("UpdateMode_SetsCoordinatorFailoverMode").Object,
            GetMockOmfDataEndpointManager().Object,
            coordinator);
        failoverDataMessageProcessor.Initialize();

        failoverDataMessageProcessor.UpdateMode(FailoverMode.Hot);
        Assert.Throws<NotSupportedException>(() => coordinator.TryCreateScope(new OmfAwaitableScopeOptions(), out _));

        failoverDataMessageProcessor.UpdateMode(FailoverMode.Hot);
        Assert.Throws<NotSupportedException>(() => coordinator.TryCreateScope(new OmfAwaitableScopeOptions(), out _));

        failoverDataMessageProcessor.UpdateMode(FailoverMode.Warm);
        Assert.True(coordinator.TryCreateScope(new OmfAwaitableScopeOptions(), out var scope));
        await using var warmScopeLifetime = scope;
    }

    [Fact]
    public void FailoverDataMessageProcessor_ProcessOmfMessage_HotMode_SecondaryToSecondary_TrimBuffer_Test()
    {
        var mockLogger = new Mock<ILogger>();
        var mockConfigurationProvider = GetMockConfigurationProvider("ProcessOmfMessage_HotMode_SecondaryToPrimary");
        var mockOmfDataEndpointManager = GetMockOmfDataEndpointManager();

        using var failoverDataMessageProcessor = new FailoverDataMessageProcessor(mockLogger.Object, mockConfigurationProvider.Object, mockOmfDataEndpointManager.Object);
        failoverDataMessageProcessor.Initialize();

        failoverDataMessageProcessor.UpdateMode(FailoverMode.Hot);

        failoverDataMessageProcessor.UpdateState(FailoverRole.Secondary, DateTime.UtcNow);

        var messageToProcess = new FailoverSerializedOmfMessage(MessageType.Type, Array.Empty<byte>(), MessageAction.Default, 1);
        messageToProcess.ProcessTimeTicks = DateTime.UtcNow.Ticks;

        failoverDataMessageProcessor.ProcessOmfMessage(messageToProcess);

        Assert.Equal(FailoverMode.Hot, failoverDataMessageProcessor.CurrentFailoverMode);
        Assert.Equal(FailoverRole.Secondary, failoverDataMessageProcessor.CurrentFailoverRole);
        Assert.Empty(_sentMessages);

        failoverDataMessageProcessor.UpdateState(FailoverRole.Secondary, DateTime.UtcNow);
        failoverDataMessageProcessor.UpdateState(FailoverRole.Primary, default);

        Assert.Equal(FailoverMode.Hot, failoverDataMessageProcessor.CurrentFailoverMode);
        Assert.Equal(FailoverRole.Primary, failoverDataMessageProcessor.CurrentFailoverRole);
        Assert.True(SpinWait.SpinUntil(() => _sentMessages.Count == 0, 1500));

        failoverDataMessageProcessor.UpdateMode(FailoverMode.NotConfigured);
    }

    /// <summary>Verifies the secondary trims past an unreadable record at the head of the persistent buffer instead of stopping there.</summary>
    [Fact]
    public void UpdateState_HotSecondary_TrimsPastUnreadableRecord()
    {
        var processor = new FailoverDataMessageProcessor(new Mock<ILogger>().Object,
            GetMockConfigurationProvider(nameof(UpdateState_HotSecondary_TrimsPastUnreadableRecord)).Object,
            GetMockOmfDataEndpointManager().Object);
        using var processorLifetime = processor;
        processor.Initialize();
        processor.UpdateMode(FailoverMode.Hot);
        processor.UpdateState(FailoverRole.Secondary, default);

        var trimTime = DateTime.UtcNow;
        var records = new Queue<IFailoverSerializedOmfMessage>(new IFailoverSerializedOmfMessage[]
        {
            null,
            new FailoverSerializedOmfMessage(MessageType.Data, new byte[] { 1 }, MessageAction.Default) { ProcessTimeTicks = trimTime.Ticks - 1 },
            new FailoverSerializedOmfMessage(MessageType.Data, new byte[] { 2 }, MessageAction.Default) { ProcessTimeTicks = trimTime.Ticks + 1 },
        });
        var persistentQueue = new Mock<IPersistentMessageQueue<IFailoverSerializedOmfMessage>>();
        persistentQueue.Setup(queue => queue.TryPeek(out It.Ref<IFailoverSerializedOmfMessage>.IsAny))
            .Returns(new TryMessageDelegate((out IFailoverSerializedOmfMessage message) => records.TryPeek(out message)));
        persistentQueue.Setup(queue => queue.TryDequeue(out It.Ref<IFailoverSerializedOmfMessage>.IsAny))
            .Returns(new TryMessageDelegate((out IFailoverSerializedOmfMessage message) => records.TryDequeue(out message)));

        var queueField = typeof(FailoverDataMessageProcessor).GetField("_internalBackedUpMessageQueue", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        using var originalQueue = (FailoverBackedUpOmfMessageQueue)queueField.GetValue(processor);
        using var queueWithUnreadableHead = new FailoverBackedUpOmfMessageQueue(10, TimeSpan.FromMinutes(5), persistentQueue.Object, new Mock<ILogger>().Object);
        queueField.SetValue(processor, queueWithUnreadableHead);

        processor.UpdateState(FailoverRole.Secondary, trimTime);

        var remaining = Assert.Single(records);
        Assert.Equal(new byte[] { 2 }, remaining.MessageBody);
    }

    private delegate bool TryMessageDelegate(out IFailoverSerializedOmfMessage message);

    [Fact]
    public void FailoverDataMessageProcessor_ProcessOmfMessage_HotMode_SecondaryToSecondary_DefaultTimeReceived_NoTrimBuffer_Test()
    {
        var mockLogger = new Mock<ILogger>();
        var mockConfigurationProvider = GetMockConfigurationProvider("ProcessOmfMessage_HotMode_SecondaryToPrimary");
        var mockOmfDataEndpointManager = GetMockOmfDataEndpointManager();

        using var failoverDataMessageProcessor = new FailoverDataMessageProcessor(mockLogger.Object, mockConfigurationProvider.Object, mockOmfDataEndpointManager.Object);
        failoverDataMessageProcessor.Initialize();

        failoverDataMessageProcessor.UpdateMode(FailoverMode.Hot);

        failoverDataMessageProcessor.UpdateState(FailoverRole.Secondary, DateTime.UtcNow);

        var messageToProcess = new FailoverSerializedOmfMessage(MessageType.Type, Array.Empty<byte>(), MessageAction.Default, 1);
        messageToProcess.ProcessTimeTicks = DateTime.UtcNow.Ticks;

        failoverDataMessageProcessor.ProcessOmfMessage(messageToProcess);

        Assert.Equal(FailoverMode.Hot, failoverDataMessageProcessor.CurrentFailoverMode);
        Assert.Equal(FailoverRole.Secondary, failoverDataMessageProcessor.CurrentFailoverRole);
        Assert.Empty(_sentMessages);

        failoverDataMessageProcessor.UpdateState(FailoverRole.Secondary, default);
        failoverDataMessageProcessor.UpdateState(FailoverRole.Primary, default);

        Assert.Equal(FailoverMode.Hot, failoverDataMessageProcessor.CurrentFailoverMode);
        Assert.Equal(FailoverRole.Primary, failoverDataMessageProcessor.CurrentFailoverRole);
        Assert.True(SpinWait.SpinUntil(() => _sentMessages.Count == 1, 1500));

        failoverDataMessageProcessor.UpdateMode(FailoverMode.NotConfigured);
    }

    [Fact]
    public async Task FailoverDataMessageProcessor_ProcessOmfMessage_HotMode_PrimaryToSecondary_Test()
    {
        var mockLogger = new Mock<ILogger>();
        var mockConfigurationProvider = GetMockConfigurationProvider("ProcessOmfMessage_HotMode_PrimaryToSecondary");
        var mockOmfDataEndpointManager = GetMockOmfDataEndpointManager();

        using var failoverDataMessageProcessor = new FailoverDataMessageProcessor(mockLogger.Object, mockConfigurationProvider.Object, mockOmfDataEndpointManager.Object);
        failoverDataMessageProcessor.Initialize();

        failoverDataMessageProcessor.UpdateMode(FailoverMode.Hot);

        failoverDataMessageProcessor.UpdateState(FailoverRole.Primary, default);

        var messageToProcess = new FailoverSerializedOmfMessage(MessageType.Type, Array.Empty<byte>(), MessageAction.Default, 1);

        Assert.Equal(DateTime.MinValue, failoverDataMessageProcessor.LastDataProcessedTime);
        failoverDataMessageProcessor.ProcessOmfMessage(messageToProcess);

        Assert.True(SpinWait.SpinUntil(() => _sentMessages.Count > 0, ProcessOmfMessageTimeout));
        Assert.Equal(FailoverMode.Hot, failoverDataMessageProcessor.CurrentFailoverMode);
        Assert.Equal(FailoverRole.Primary, failoverDataMessageProcessor.CurrentFailoverRole);
        Assert.Single(_sentMessages);
        Assert.Equal(messageToProcess.MessageType, _sentMessages[0].MessageType);
        Assert.Equal(messageToProcess.ItemCount, _sentMessages[0].ItemCount);
        await Task.Delay(100);

        Assert.NotEqual(DateTime.MinValue, failoverDataMessageProcessor.LastDataProcessedTime);

        var cachedLastDataProcessedTime = failoverDataMessageProcessor.LastDataProcessedTime;

        failoverDataMessageProcessor.UpdateState(FailoverRole.Secondary, default);

        var secondMessageToProcess = new FailoverSerializedOmfMessage(MessageType.Data, Array.Empty<byte>(), MessageAction.Default, 2);

        failoverDataMessageProcessor.ProcessOmfMessage(secondMessageToProcess);

        Assert.Equal(FailoverMode.Hot, failoverDataMessageProcessor.CurrentFailoverMode);
        Assert.Equal(FailoverRole.Secondary, failoverDataMessageProcessor.CurrentFailoverRole);
        Assert.Equal(cachedLastDataProcessedTime, failoverDataMessageProcessor.LastDataProcessedTime);
        Assert.Single(_sentMessages);

        failoverDataMessageProcessor.UpdateMode(FailoverMode.NotConfigured);
    }

    [Theory]
    [InlineData(FailoverMode.Warm)]
    [InlineData(FailoverMode.Cold)]
    public void FailoverDataMessageProcessor_ProcessOmfMessage_NonHotMode_SecondaryToPrimary_Test(FailoverMode nonHotMode)
    {
        var mockLogger = new Mock<ILogger>();
        List<string> logMessages = new();
        mockLogger.Setup(logger => logger.Log(LogLevel.Debug, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception>(), (Func<It.IsAnyType, Exception, string>)It.IsAny<object>()))
            .Callback((LogLevel logLevel, EventId eventId, dynamic message, object exception, object func) =>
            {
                logMessages.Add(message.ToString());
            });

        var mockConfigurationProvider = GetMockConfigurationProvider("ProcessOmfMessage_NonHotMode_SecondaryToPrimary");
        var mockOmfDataEndpointManager = GetMockOmfDataEndpointManager();

        using var failoverDataMessageProcessor = new FailoverDataMessageProcessor(mockLogger.Object, mockConfigurationProvider.Object, mockOmfDataEndpointManager.Object);
        failoverDataMessageProcessor.Initialize();

        failoverDataMessageProcessor.UpdateMode(nonHotMode);

        failoverDataMessageProcessor.UpdateState(FailoverRole.Secondary, default);

        var messageToProcess = new FailoverSerializedOmfMessage(MessageType.Type, Array.Empty<byte>(), MessageAction.Default, 1);

        failoverDataMessageProcessor.ProcessOmfMessage(messageToProcess);

        Assert.Equal(nonHotMode, failoverDataMessageProcessor.CurrentFailoverMode);
        Assert.Equal(FailoverRole.Secondary, failoverDataMessageProcessor.CurrentFailoverRole);
        Assert.Single(_sentMessages);
        Assert.Single(logMessages);

        failoverDataMessageProcessor.UpdateState(FailoverRole.Primary, default);

        var secondMessageToProcess = new FailoverSerializedOmfMessage(MessageType.Data, Array.Empty<byte>(), MessageAction.Default, 2);

        failoverDataMessageProcessor.ProcessOmfMessage(secondMessageToProcess);

        Assert.Equal(nonHotMode, failoverDataMessageProcessor.CurrentFailoverMode);
        Assert.Equal(FailoverRole.Primary, failoverDataMessageProcessor.CurrentFailoverRole);
        Assert.Equal(2, _sentMessages.Count);
        Assert.Equal(messageToProcess.MessageType, _sentMessages[0].MessageType);
        Assert.Equal(messageToProcess.ItemCount, _sentMessages[0].ItemCount);
        Assert.Equal(secondMessageToProcess.MessageType, _sentMessages[1].MessageType);
        Assert.Equal(secondMessageToProcess.ItemCount, _sentMessages[1].ItemCount);

        failoverDataMessageProcessor.UpdateMode(FailoverMode.NotConfigured);
    }

    [Theory]
    [InlineData(FailoverMode.Warm)]
    [InlineData(FailoverMode.Cold)]
    public void FailoverDataMessageProcessor_ProcessOmfMessage_NonHotMode_PrimaryToSecondary_Test(FailoverMode nonHotMode)
    {
        var mockLogger = new Mock<ILogger>();
        List<string> logMessages = new();
        mockLogger.Setup(logger => logger.Log(LogLevel.Debug, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception>(), (Func<It.IsAnyType, Exception, string>)It.IsAny<object>()))
            .Callback((LogLevel logLevel, EventId eventId, dynamic message, object exception, object func) =>
            {
                logMessages.Add(message.ToString());
            });

        var mockConfigurationProvider = GetMockConfigurationProvider("ProcessOmfMessage_NonHotMode_PrimaryToSecondary");
        var mockOmfDataEndpointManager = GetMockOmfDataEndpointManager();

        using var failoverDataMessageProcessor = new FailoverDataMessageProcessor(mockLogger.Object, mockConfigurationProvider.Object, mockOmfDataEndpointManager.Object);
        failoverDataMessageProcessor.Initialize();

        failoverDataMessageProcessor.UpdateMode(nonHotMode);

        failoverDataMessageProcessor.UpdateState(FailoverRole.Primary, default);

        var messageToProcess = new FailoverSerializedOmfMessage(MessageType.Type, Array.Empty<byte>(), MessageAction.Default, 1);

        Assert.Equal(DateTime.MinValue, failoverDataMessageProcessor.LastDataProcessedTime);

        failoverDataMessageProcessor.ProcessOmfMessage(messageToProcess);

        Assert.NotEqual(DateTime.MinValue, failoverDataMessageProcessor.LastDataProcessedTime);

        var cachedLastDataProcessedTime = failoverDataMessageProcessor.LastDataProcessedTime;

        Assert.Equal(nonHotMode, failoverDataMessageProcessor.CurrentFailoverMode);
        Assert.Equal(FailoverRole.Primary, failoverDataMessageProcessor.CurrentFailoverRole);
        Assert.Single(_sentMessages);
        Assert.Equal(messageToProcess.MessageType, _sentMessages[0].MessageType);
        Assert.Equal(messageToProcess.ItemCount, _sentMessages[0].ItemCount);

        failoverDataMessageProcessor.UpdateState(FailoverRole.Secondary, default);

        var secondMessageToProcess = new FailoverSerializedOmfMessage(MessageType.Data, Array.Empty<byte>(), MessageAction.Default, 2);

        failoverDataMessageProcessor.ProcessOmfMessage(secondMessageToProcess);

        Assert.Equal(nonHotMode, failoverDataMessageProcessor.CurrentFailoverMode);
        Assert.True(cachedLastDataProcessedTime < failoverDataMessageProcessor.LastDataProcessedTime);
        Assert.Equal(FailoverRole.Secondary, failoverDataMessageProcessor.CurrentFailoverRole);
        Assert.Equal(2, _sentMessages.Count);
        Assert.Single(logMessages);

        failoverDataMessageProcessor.UpdateMode(FailoverMode.NotConfigured);
    }

    [Fact]
    public void FailoverDataMessageProcessor_Dispose_TaskRunning_Test()
    {
        var mockLogger = new Mock<ILogger>();
        var mockConfigurationProvider = GetMockConfigurationProvider("Dispose_TaskRunning");
        var mockOmfDataEndpointManager = GetMockOmfDataEndpointManager();

        using var failoverDataMessageProcessor = new FailoverDataMessageProcessor(mockLogger.Object, mockConfigurationProvider.Object, mockOmfDataEndpointManager.Object);
        failoverDataMessageProcessor.Initialize();

        failoverDataMessageProcessor.UpdateMode(FailoverMode.Hot);

        failoverDataMessageProcessor.UpdateState(FailoverRole.Primary, default);

        var messageToProcess = new FailoverSerializedOmfMessage(MessageType.Type, Array.Empty<byte>(), MessageAction.Default, 1);

        failoverDataMessageProcessor.ProcessOmfMessage(messageToProcess);

        Assert.True(SpinWait.SpinUntil(() => _sentMessages.Count > 0, ProcessOmfMessageTimeout));
        Assert.Equal(FailoverMode.Hot, failoverDataMessageProcessor.CurrentFailoverMode);
        Assert.Equal(FailoverRole.Primary, failoverDataMessageProcessor.CurrentFailoverRole);
        Assert.Single(_sentMessages);
        Assert.Equal(messageToProcess.MessageType, _sentMessages[0].MessageType);
        Assert.Equal(messageToProcess.ItemCount, _sentMessages[0].ItemCount);
    }

    [Fact]
    public void FailoverDataMessageProcessor_LastDataProcessedTime_UtcTime_Test()
    {
        var mockLogger = new Mock<ILogger>();
        var mockConfigurationProvider = GetMockConfigurationProvider("LastDataProcessedTime_UtcTime_Test");
        var mockOmfDataEndpointManager = GetMockOmfDataEndpointManager();
        var utcTimeNow = DateTime.UtcNow;

        using var failoverDataMessageProcessor = new FailoverDataMessageProcessor(mockLogger.Object, mockConfigurationProvider.Object, mockOmfDataEndpointManager.Object);
        failoverDataMessageProcessor.Initialize();

        failoverDataMessageProcessor.UpdateMode(FailoverMode.Hot);
        
        failoverDataMessageProcessor.UpdateState(FailoverRole.Primary, utcTimeNow);

        var messageToProcess = new FailoverSerializedOmfMessage(MessageType.Type, Array.Empty<byte>(), MessageAction.Default, 1);

        failoverDataMessageProcessor.ProcessOmfMessage(messageToProcess);

        // The LastDataProcessedTime is set AFTER a message a processed. Processing another message guarantees that the LastDataProcessedTime has been set.
        failoverDataMessageProcessor.ProcessOmfMessage(messageToProcess);

        Assert.True(SpinWait.SpinUntil(() => _sentMessages.Count > 1, ProcessOmfMessageTimeout));

        var returnedLastDataProcessedTime = failoverDataMessageProcessor.LastDataProcessedTime;

        Assert.Equal(DateTimeKind.Utc, returnedLastDataProcessedTime.Kind);
        Assert.True(returnedLastDataProcessedTime > utcTimeNow);
    }

    /// <summary>Verifies neither the processor nor its interface exposes an opt-in mode overload.</summary>
    [Fact]
    public void UpdateMode_WhenInspectingPublicApi_ExposesOnlySingleParameter()
    {
        var signature = new[] { typeof(FailoverMode), typeof(bool) };
        Assert.Null(typeof(IFailoverDataMessageProcessor).GetMethod(nameof(IFailoverDataMessageProcessor.UpdateMode), signature));
        Assert.Null(typeof(FailoverDataMessageProcessor).GetMethod(nameof(FailoverDataMessageProcessor.UpdateMode), signature));
    }

    /// <summary>Verifies legacy hot progress is exactly the last buffered handoff timestamp, does not grow while idle, and emits V3-compatible writer bodies.</summary>
    [Fact]
    public async Task LastDataProcessedTime_LegacyHot_IsExactLastHandoffWithoutAcceptanceQueryOrIdleExtension()
    {
        var endpoint = GetMockOmfDataEndpointManager();
        using var processor = new FailoverDataMessageProcessor(new Mock<ILogger>().Object,
            GetMockConfigurationProvider(nameof(LastDataProcessedTime_LegacyHot_IsExactLastHandoffWithoutAcceptanceQueryOrIdleExtension)).Object,
            endpoint.Object);
        processor.Initialize();
        processor.UpdateMode(FailoverMode.Hot);
        var body = new SerializedOmfMessage(MessageType.Instance, new byte[] { 1, 2 }, MessageAction.Update, 3, OmfVersion.Omf20, PartitionKey.Key5);
        processor.ProcessOmfMessage(body);
        Thread.Sleep(1);
        var beforeLast = DateTime.UtcNow;
        processor.ProcessOmfMessage(body);
        var afterLast = DateTime.UtcNow;
        Assert.Equal(DateTime.MinValue, processor.LastDataProcessedTime);

        processor.UpdateState(FailoverRole.Primary, default);
        Assert.True(SpinWait.SpinUntil(() => _sentMessages.Count == 2, TimeSpan.FromSeconds(10)));
        var lastHandoff = processor.LastDataProcessedTime;
        Assert.InRange(lastHandoff, beforeLast, afterLast);
        await Task.Delay(20);
        Assert.Equal(lastHandoff, processor.LastDataProcessedTime);
        processor.UpdateState(FailoverRole.Secondary, default);
        Assert.Equal(lastHandoff, processor.LastDataProcessedTime);
        Assert.Equal(DateTimeKind.Utc, processor.LastDataProcessedTime.Kind);

        var persistence = new Mock<IPersistentQueue>();
        using var writerQueue = new PersistentOmfMessageQueue("legacy-writer", persistence.Object, new Mock<ILogger>().Object);
        Assert.All(_sentMessages, sent =>
        {
            Assert.Null(sent.SerializedMessageId);
            Assert.Equal(body.MessageBody, sent.MessageBody);
            Assert.Equal(body.MessageType, sent.MessageType);
            Assert.Equal(body.MessageAction, sent.MessageAction);
            Assert.Equal(body.ItemCount, sent.ItemCount);
            Assert.Equal(body.OmfVersion, sent.OmfVersion);
            Assert.Equal(body.PartitionKey, sent.PartitionKey);
            writerQueue.Enqueue(sent);
        });
        persistence.Verify(queue => queue.Enqueue(It.Is<DataItem>(item => item.Version == DataItemVersion.V3 && item.TrackingId == null)), Times.Exactly(2));
        persistence.Verify(queue => queue.Enqueue(It.IsAny<DataItem>()), Times.Exactly(2));
    }

    /// <summary>Verifies legacy failover buffering still stamps local process ticks and trims only the covered body before promotion.</summary>
    [Fact]
    public void ProcessOmfMessage_LegacyHot_RetainsTrimTicksButDoesNotForwardThemToWriter()
    {
        var endpoint = GetMockOmfDataEndpointManager();
        using var processor = new FailoverDataMessageProcessor(new Mock<ILogger>().Object,
            GetMockConfigurationProvider(nameof(ProcessOmfMessage_LegacyHot_RetainsTrimTicksButDoesNotForwardThemToWriter)).Object,
            endpoint.Object);
        processor.Initialize();
        processor.UpdateMode(FailoverMode.Hot);
        processor.ProcessOmfMessage(new SerializedOmfMessage(MessageType.Data, new byte[] { 1 }, MessageAction.Default));
        var afterFirst = DateTime.UtcNow;
        Thread.Sleep(1);
        var beforeSecond = DateTime.UtcNow;
        processor.ProcessOmfMessage(new SerializedOmfMessage(MessageType.Data, new byte[] { 2 }, MessageAction.Default));
        var afterSecond = DateTime.UtcNow;

        processor.UpdateState(FailoverRole.Secondary, afterFirst);
        processor.UpdateState(FailoverRole.Primary, default);
        Assert.True(SpinWait.SpinUntil(() => _sentMessages.Count == 1, TimeSpan.FromSeconds(10)));
        processor.UpdateState(FailoverRole.Secondary, default);

        var sent = Assert.Single(_sentMessages);
        Assert.Equal(new byte[] { 2 }, sent.MessageBody);
        Assert.Null(sent.SerializedMessageId);
        Assert.InRange(processor.LastDataProcessedTime, beforeSecond, afterSecond);
    }

    /// <summary>
    /// Verifies that the hot primary's buffer consumer keeps dispatching while another thread holds
    /// the processor lock, so incoming writes cannot stall delivery of buffered bodies.
    /// </summary>
    [Fact]
    public void ConsumeInternalDataQueue_HotPrimaryWhileProcessorLockHeld_StillDispatches()
    {
        var endpoint = GetMockOmfDataEndpointManager();
        using var processor = new FailoverDataMessageProcessor(new Mock<ILogger>().Object,
            GetMockConfigurationProvider(nameof(ConsumeInternalDataQueue_HotPrimaryWhileProcessorLockHeld_StillDispatches)).Object,
            endpoint.Object);
        processor.Initialize();
        processor.UpdateMode(FailoverMode.Hot);
        processor.UpdateState(FailoverRole.Primary, default);
        var processorLock = TestUtilities.GetFieldValueFromObject("_lockObject", processor);
        var queue = (FailoverBackedUpOmfMessageQueue)TestUtilities.GetFieldValueFromObject("_internalBackedUpMessageQueue", processor);

        Monitor.Enter(processorLock);
        try
        {
            queue.Enqueue(new FailoverSerializedOmfMessage(MessageType.Data, new byte[] { 1 }, MessageAction.Default) { ProcessTimeTicks = 42 });

            Assert.True(SpinWait.SpinUntil(() => _sentMessages.Count == 1, TimeSpan.FromSeconds(10)));
        }
        finally
        {
            Monitor.Exit(processorLock);
        }

        Assert.Equal(new DateTime(42, DateTimeKind.Utc), processor.LastDataProcessedTime);
    }

    /// <summary>
    /// Verifies that the heartbeat can read <see cref="FailoverDataMessageProcessor.LastDataProcessedTime"/>
    /// while another thread holds the processor lock, for example during a slow send, and gets the last hand-off time.
    /// </summary>
    /// <param name="mode">The failover mode that selects which hand-off time is reported.</param>
    [Theory]
    [InlineData(FailoverMode.Warm)]
    [InlineData(FailoverMode.Hot)]
    public void LastDataProcessedTime_WhileProcessorLockHeld_ReturnsWithoutWaiting(FailoverMode mode)
    {
        using var processor = new FailoverDataMessageProcessor(new Mock<ILogger>().Object,
            GetMockConfigurationProvider($"{nameof(LastDataProcessedTime_WhileProcessorLockHeld_ReturnsWithoutWaiting)}_{mode}").Object,
            GetMockOmfDataEndpointManager().Object);
        processor.Initialize();
        processor.UpdateMode(mode);
        processor.UpdateState(FailoverRole.Primary, default);
        processor.ProcessOmfMessage(new SerializedOmfMessage(MessageType.Data, new byte[] { 1 }, MessageAction.Default));
        Assert.True(SpinWait.SpinUntil(() => _sentMessages.Count == 1, TimeSpan.FromSeconds(10)));
        var expected = processor.LastDataProcessedTime;
        Assert.NotEqual(default, expected);
        var processorLock = TestUtilities.GetFieldValueFromObject("_lockObject", processor);

        var actual = default(DateTime);
        var reader = new Thread(() => actual = processor.LastDataProcessedTime) { IsBackground = true };
        Monitor.Enter(processorLock);
        try
        {
            reader.Start();
            Assert.True(reader.Join(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            Monitor.Exit(processorLock);
        }

        Assert.Equal(expected, actual);
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing || _disposed)
        {
            return;
        }

        try
        {
            if (Directory.Exists(_commonApplicationDataPath))
            {
                Directory.Delete(_commonApplicationDataPath, true);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error cleaning up {nameof(FailoverDataMessageProcessor_Tests)}: {ex}");
        }

        _disposed = true;
    }

    private Mock<IConfigurationProvider> GetMockConfigurationProvider(string methodId)
    {
        var mockConfigurationProvider = new Mock<IConfigurationProvider>();
        mockConfigurationProvider.Setup(x => x.GetCommonApplicationDataDirectoryPath(It.IsAny<string>())).Returns(
            Path.Combine(_commonApplicationDataPath, methodId));
        return mockConfigurationProvider;
    }

    private Mock<IOmfDataEndpointManager> GetMockOmfDataEndpointManager()
    {
        var mockOmfDataEndpointManager = new Mock<IOmfDataEndpointManager>();
        // Legacy handoff progress must not query endpoint acceptance, even when it is unknown.
        mockOmfDataEndpointManager.Setup(x => x.SendMessage(It.IsAny<ISerializedOmfMessage>())).Callback((ISerializedOmfMessage message) =>
        {
            _sentMessages.Add(message);
        });

        return mockOmfDataEndpointManager;
    }
}
