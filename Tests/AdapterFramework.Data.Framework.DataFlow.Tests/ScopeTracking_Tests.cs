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
#pragma warning disable CS0618 // The Action<Message> constructor lets these tests observe instance output without a schema block.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AdapterFramework.Data.DataModel;
using AdapterFramework.Data.Framework.Abstractions.DataFlow;
using AdapterFramework.Data.Framework.Abstractions.MessageProcessing.Awaitable;
using AdapterFramework.Data.Framework.Abstractions.Messages;
using AdapterFramework.Data.Framework.Messages;
using AdapterFramework.Data.Framework.Messages.Awaitable;
using AdapterFramework.Data.Framework.Serialization;
using AdapterFramework.Data.Framework.Tests.Helper;
using Xunit;

namespace AdapterFramework.Data.Framework.DataFlow.Tests;

/// <summary>
/// Tests how the OMF 2.0 grouping and serialization blocks carry scope identity, forward seal barriers, and report bodies to the coordinator.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Posted messages are disposed by the SerializationBlock handler")]
public class ScopeTracking_Tests
{
    private const int WaitTime = 5000;
    private const int NoFlushTime = 60000;
    private const string EndpointId = "endpoint";

    /// <summary>
    /// Verifies that a flushed instance message records the scope of every scoped value and relationship while unscoped items stay unscoped,
    /// and that a flush-on-seal barrier flushes the buffer and then forwards a materialization barrier.
    /// </summary>
    [Fact]
    public void InstanceGroupingBlock_SealWithFlushOnSeal_FlushesSidecarThenForwardsBarrier()
    {
        var flushed = new ConcurrentQueue<Message>();
        using var block = new InstanceGroupingBlock(new TestLogger(), -1, flushed.Enqueue, DeliverEnvelope, 1000, NoFlushTime, CancellationToken.None);
        var a = new TestScope();
        var b = new TestScope();

        block.Post(new DataMessage("s1", Classification.Dynamic, 1, MessageAction.Default) { Scope = a });
        block.Post(new DataMessage("s1", Classification.Dynamic, 2, MessageAction.Default));
        block.Post(new BulkDataMessage("s1", Classification.Dynamic, [3, 4], MessageAction.Default) { Scope = a });
        block.Post(new DataMessage("s2", Classification.Dynamic, 5, MessageAction.Default) { Scope = b });
        block.Post(new RelationshipMessage(new Link(null, null), MessageAction.Default));
        block.Post(new RelationshipMessage(new Link(null, null), MessageAction.Default) { Scope = a });
        block.Post(new ScopeSealBarrier(a, flushOnSeal: true, expectedBarrierCount: 2));

        Assert.True(SpinWait.SpinUntil(() => flushed.Count == 2, WaitTime));
        var messages = flushed.ToArray();
        var instance = Assert.IsType<InstanceMessage>(messages[0]);
        var barrier = Assert.IsType<ScopeMaterializationBarrier>(messages[1]);
        Assert.Same(a, barrier.Scope);
        Assert.Equal(2, barrier.ExpectedBarrierCount);

        var values = Membership(instance.Sidecar, ScopeSidecarKind.StreamingData, instance.StreamingDataObjectCount);
        Assert.Equal(3, values[a]);
        Assert.Equal(1, values[b]);
        var relationships = Membership(instance.Sidecar, ScopeSidecarKind.Relationships, instance.RelationshipCount);
        Assert.Equal(1, relationships[a]);
        Assert.False(relationships.ContainsKey(b));
    }

    /// <summary>
    /// Verifies that a seal barrier for a scope with nothing buffered in the block is forwarded as a materialization barrier at once.
    /// </summary>
    [Fact]
    public void InstanceGroupingBlock_SealForUnbufferedScope_ForwardsBarrierImmediately()
    {
        var flushed = new ConcurrentQueue<Message>();
        using var block = new InstanceGroupingBlock(new TestLogger(), -1, flushed.Enqueue, DeliverEnvelope, 1000, NoFlushTime, CancellationToken.None);
        var a = new TestScope();

        block.Post(new DataMessage("s1", Classification.Dynamic, 1, MessageAction.Default) { Scope = new TestScope() });
        block.Post(new ScopeSealBarrier(a, flushOnSeal: false, expectedBarrierCount: 2));

        Assert.True(SpinWait.SpinUntil(() => !flushed.IsEmpty, WaitTime));
        var barrier = Assert.IsType<ScopeMaterializationBarrier>(Assert.Single(flushed));
        Assert.Same(a, barrier.Scope);
    }

    /// <summary>
    /// Verifies that without flush-on-seal the materialization barrier waits for the next flush, and that it follows the partition-key
    /// message when the flush returns early after emitting only partitioned streams.
    /// </summary>
    [Fact]
    public async Task InstanceGroupingBlock_SealWithoutFlushOnSeal_ForwardsBarrierAfterPartitionedFlush()
    {
        var flushed = new ConcurrentQueue<Message>();
        using var block = new InstanceGroupingBlock(new TestLogger(), -1, flushed.Enqueue, DeliverEnvelope, 1000, NoFlushTime, CancellationToken.None);
        var a = new TestScope();

        block.Post(new DataMessage("s1", Classification.Dynamic, 1, MessageAction.Default, PartitionKey.Key2) { Scope = a });
        block.Post(new ScopeSealBarrier(a, flushOnSeal: false, expectedBarrierCount: 2));
        await Task.Delay(200);
        Assert.True(flushed.IsEmpty);

        block.Post(new CommandMessage(true));

        Assert.True(SpinWait.SpinUntil(() => flushed.Count == 2, WaitTime));
        var messages = flushed.ToArray();
        var instance = Assert.IsType<InstanceMessage>(messages[0]);
        Assert.Equal(PartitionKey.Key2, instance.PartitionKey);
        Assert.Equal(1, Membership(instance.Sidecar, ScopeSidecarKind.StreamingData, instance.StreamingDataObjectCount)[a]);
        Assert.Same(a, Assert.IsType<ScopeMaterializationBarrier>(messages[1]).Scope);
    }

    /// <summary>
    /// Verifies that a schema message records a scoped type and the relationships embedded in it, while an unscoped container stays unscoped.
    /// </summary>
    [Fact]
    public void SchemaGroupingBlock_ScopedTypeWithRelationships_RecordsTypeAndRelationships()
    {
        var flushed = new ConcurrentQueue<Message>();
        using var block = new SchemaGroupingBlock(new TestLogger(), -1, flushed.Enqueue, 1000, 1000, NoFlushTime, CancellationToken.None);
        var a = new TestScope();
        var type = new StaticDataType { Id = "type", Relationships = [new Link(null, null), new Link(null, null)] };

        block.Post(new OmfMessage<DataStream>(1, [new DataStream { Id = "stream" }], MessageAction.Default));
        block.Post(new OmfMessage<DataType>(1, [type], MessageAction.Default) { Scope = a });
        block.Post(new ScopeSealBarrier(a, flushOnSeal: true, expectedBarrierCount: 2));

        Assert.True(SpinWait.SpinUntil(() => flushed.Count == 2, WaitTime));
        var schema = Assert.IsType<SchemaMessage>(flushed.First());
        Assert.Equal(1, Membership(schema.Sidecar, ScopeSidecarKind.Types, schema.TypeCount)[a]);
        Assert.Equal(2, Membership(schema.Sidecar, ScopeSidecarKind.Relationships, schema.RelationshipCount)[a]);
        Assert.Empty(Membership(schema.Sidecar, ScopeSidecarKind.Containers, schema.ContainerCount));
        Assert.Equal(2, type.Relationships.Count);
    }

    /// <summary>
    /// Verifies that when one stream is split into several bodies, each scope's values are registered with the bodies that carry them,
    /// so both scopes are accepted once every body is accepted.
    /// </summary>
    [Fact]
    public async Task SerializationBlock_SplitStream_RegistersEveryScopedValue()
    {
        using var coordinator = CreateCoordinator();
        var a = CreateScope(coordinator);
        var b = CreateScope(coordinator);
        var bodies = new ConcurrentQueue<ISerializedOmfMessage>();
        using var block = CreateSerializationBlock(coordinator, 400, bodies);

        var stream = new StreamingDataInstance { Id = "s", Values = Enumerable.Range(0, 10).Select(_ => (object)new string('x', 100)).ToList() };
        var sidecar = new InstanceScopeSidecar([a, b], [[new ScopeRange(0, 0, 5), new ScopeRange(1, 5, 5)]], null, null, null);
        coordinator.RecordAdmitted(a, 5);
        coordinator.RecordAdmitted(b, 5);
        block.Post(new InstanceMessage([stream], null, null, null, 1, 10, 0, 0, 0, MessageAction.Default) { Sidecar = sidecar });
        block.Post(new ScopeMaterializationBarrier(a, 1));
        block.Post(new ScopeMaterializationBarrier(b, 1));
        a.Seal();
        b.Seal();

        var resultA = await a.WaitForAcceptanceAsync(TimeSpan.FromMilliseconds(WaitTime));
        var resultB = await b.WaitForAcceptanceAsync(TimeSpan.FromMilliseconds(WaitTime));

        Assert.Equal(OmfAcceptanceOutcome.Accepted, resultA.Outcome);
        Assert.Equal(OmfAcceptanceOutcome.Accepted, resultB.Outcome);
        Assert.True(bodies.Count > 1);
        Assert.Equal(10, bodies.Sum(body => body.ItemCount));
        Assert.InRange(resultA.Deliveries.Count + resultB.Deliveries.Count, bodies.Count, bodies.Count + 1);
        await a.DisposeAsync();
        await b.DisposeAsync();
    }

    [Fact]
    public async Task SerializationBlock_CollocatedGroups_PreserveReorderedScopeMembership()
    {
        using var coordinator = CreateCoordinator();
        await using var a = CreateScope(coordinator);
        await using var b = CreateScope(coordinator);
        var bodies = new ConcurrentQueue<ISerializedOmfMessage>();
        var events = new[]
        {
            new Event { Id = "a", TypeId = "event", Value = "value" },
            new Event { Id = "b", TypeId = "event", Value = "value" },
        };
        var entities = new[]
        {
            new StaticStreamData { InstanceId = "b", Id = "entity", Value = "value" },
            new StaticStreamData { InstanceId = "a", Id = "entity", Value = "value" },
        };
        var links = new[]
        {
            new Link(new RelationshipLinkNode("b", "event"), new RelationshipLinkNode("target", "entity")),
            new Link(new RelationshipLinkNode("a", "event"), new RelationshipLinkNode("target", "entity")),
        };
        var fullSize = new OmfJsonSerializer().Serialize(new InstanceMessageWrapper
        {
            Events = events,
            Entities = entities,
            Relationships = links,
        }).Length;
        using var block = CreateSerializationBlock(coordinator, fullSize * 3 / 4, bodies);
        coordinator.RecordAdmitted(a, 3);
        coordinator.RecordAdmitted(b, 3);
        await block.PostAsync(new InstanceMessage(null, entities, events, links, 0, 0, 2, 2, 2, MessageAction.Default)
        {
            Sidecar = new InstanceScopeSidecar([a, b], null, [1, 0], [0, 1], [1, 0]),
        });
        await block.PostAsync(new ScopeMaterializationBarrier(a, 1));
        await block.PostAsync(new ScopeMaterializationBarrier(b, 1));

        var resultA = await a.WaitForAcceptanceAsync(TimeSpan.FromMilliseconds(WaitTime));
        var resultB = await b.WaitForAcceptanceAsync(TimeSpan.FromMilliseconds(WaitTime));

        Assert.Equal(OmfAcceptanceOutcome.Accepted, resultA.Outcome);
        Assert.Equal(OmfAcceptanceOutcome.Accepted, resultB.Outcome);
        var deliveryA = Assert.Single(resultA.Deliveries);
        var deliveryB = Assert.Single(resultB.Deliveries);
        Assert.NotEqual(deliveryA.SerializedMessageId, deliveryB.SerializedMessageId);
        Assert.Equal(2, bodies.Count);
        foreach (var body in bodies)
        {
            var id = Assert.IsType<SerializedOmfMessage>(body).SerializedMessageId;
            var expectedId = id == deliveryA.SerializedMessageId ? "a" : "b";
            using var json = JsonDocument.Parse(body.MessageBody);
            Assert.Equal(3, body.ItemCount);
            Assert.Equal(expectedId, Assert.Single(json.RootElement.GetProperty("events").EnumerateArray()).GetProperty("id").GetString());
            Assert.Equal(expectedId, Assert.Single(json.RootElement.GetProperty("entities").EnumerateArray()).GetProperty("id").GetString());
            Assert.Equal(expectedId, Assert.Single(json.RootElement.GetProperty("relationships").EnumerateArray()).GetProperty("source").GetProperty("id").GetString());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SerializationBlock_OversizedGroup_ReportsDropsOnlyToOwningScope(bool withRelationship)
    {
        using var coordinator = CreateCoordinator();
        await using var dropped = CreateScope(coordinator);
        await using var accepted = CreateScope(coordinator);
        var bodies = new ConcurrentQueue<ISerializedOmfMessage>();
        using var block = CreateSerializationBlock(coordinator, 300, bodies);
        var events = new[] { new Event { Id = "instance", TypeId = "event", Value = new string('x', 1000) } };
        var entities = new[] { new StaticStreamData { InstanceId = "instance", Id = "entity", Value = "small" } };
        Link[] links = withRelationship
            ? [new Link(new RelationshipLinkNode("instance", "event"), new RelationshipLinkNode("target", "entity"))]
            : [];
        coordinator.RecordAdmitted(dropped, 1);
        coordinator.RecordAdmitted(accepted, 1 + links.Length);
        await block.PostAsync(new InstanceMessage(null, entities, events, links, 0, 0, 1, 1, links.Length, MessageAction.Default)
        {
            Sidecar = new InstanceScopeSidecar([dropped, accepted], null, [1], [0], withRelationship ? [1] : null),
        });
        await block.PostAsync(new ScopeMaterializationBarrier(dropped, 1));
        await block.PostAsync(new ScopeMaterializationBarrier(accepted, 1));

        var droppedResult = await dropped.WaitForAcceptanceAsync(TimeSpan.FromMilliseconds(WaitTime));
        var acceptedResult = await accepted.WaitForAcceptanceAsync(TimeSpan.FromMilliseconds(WaitTime));

        Assert.Equal(OmfAcceptanceOutcome.AcceptedWithDrops, droppedResult.Outcome);
        Assert.Equal(OmfReasonCode.ItemTooLarge, droppedResult.Reason.Code);
        Assert.Empty(droppedResult.Deliveries);
        Assert.Equal(OmfAcceptanceOutcome.Accepted, acceptedResult.Outcome);
        Assert.Equal(1 + links.Length, bodies.Sum(body => body.ItemCount));
        Assert.All(bodies, body => Assert.NotNull(Assert.IsType<SerializedOmfMessage>(body).SerializedMessageId));
        Assert.Equal(bodies.Count, acceptedResult.Deliveries.Count);
    }

    /// <summary>
    /// Verifies that an oversized value is dropped with ItemTooLarge while its scope succeeds after the smaller value is accepted.
    /// </summary>
    [Fact]
    public async Task SerializationBlock_OversizedValue_AcceptedWithDropsWithItemTooLarge()
    {
        using var coordinator = CreateCoordinator();
        var a = CreateScope(coordinator);
        var bodies = new ConcurrentQueue<ISerializedOmfMessage>();
        using var block = CreateSerializationBlock(coordinator, 300, bodies);

        var stream = new StreamingDataInstance { Id = "s", Values = ["small", new string('x', 1000)] };
        var sidecar = new InstanceScopeSidecar([a], [[new ScopeRange(0, 0, 2)]], null, null, null);
        coordinator.RecordAdmitted(a, 2);
        block.Post(new InstanceMessage([stream], null, null, null, 1, 2, 0, 0, 0, MessageAction.Default) { Sidecar = sidecar });
        block.Post(new ScopeMaterializationBarrier(a, 1));
        a.Seal();

        var result = await a.WaitForAcceptanceAsync(TimeSpan.FromMilliseconds(WaitTime));

        Assert.Equal(OmfAcceptanceOutcome.AcceptedWithDrops, result.Outcome);
        Assert.Equal(OmfReasonCode.ItemTooLarge, result.Reason.Code);
        Assert.Equal(1, Assert.Single(bodies).ItemCount);
        Assert.Equal(OmfDeliveryState.Accepted, Assert.Single(result.Deliveries).State);
        await a.DisposeAsync();
    }

    /// <summary>
    /// Verifies that an oversized entity is dropped rather than split forever, while the remaining entity is accepted with drops.
    /// </summary>
    [Fact]
    public async Task SerializationBlock_OversizedEntity_AcceptedWithDropsWithItemTooLarge()
    {
        using var coordinator = CreateCoordinator();
        var a = CreateScope(coordinator);
        var bodies = new ConcurrentQueue<ISerializedOmfMessage>();
        using var block = CreateSerializationBlock(coordinator, 300, bodies);

        var entities = new[] { new StaticStreamData { Id = "small" }, new StaticStreamData { Id = "large", Value = new string('x', 1000) } };
        coordinator.RecordAdmitted(a, 2);
        block.Post(new InstanceMessage(null, entities, null, null, 0, 0, 2, 0, 0, MessageAction.Default) { Sidecar = new InstanceScopeSidecar([a], null, [0, 0], null, null) });
        block.Post(new ScopeMaterializationBarrier(a, 1));
        a.Seal();

        var result = await a.WaitForAcceptanceAsync(TimeSpan.FromMilliseconds(WaitTime));

        Assert.Equal(OmfAcceptanceOutcome.AcceptedWithDrops, result.Outcome);
        Assert.Equal(OmfReasonCode.ItemTooLarge, result.Reason.Code);
        Assert.Single(bodies);
        await a.DisposeAsync();
    }

    /// <summary>
    /// Verifies that dropping the only oversized value still materializes its scope successfully without emitting a body.
    /// </summary>
    [Fact]
    public async Task SerializationBlock_OnlyOversizedValue_AcceptedWithDropsWithoutBodies()
    {
        using var coordinator = CreateCoordinator();
        await using var scope = CreateScope(coordinator);
        var bodies = new ConcurrentQueue<ISerializedOmfMessage>();
        using var block = CreateSerializationBlock(coordinator, 300, bodies);

        var stream = new StreamingDataInstance { Id = "s", Values = [new string('x', 1000)] };
        coordinator.RecordAdmitted(scope, 1);
        await block.PostAsync(new InstanceMessage([stream], null, null, null, 1, 1, 0, 0, 0, MessageAction.Default)
        {
            Sidecar = new InstanceScopeSidecar([scope], [[new ScopeRange(0, 0, 1)]], null, null, null),
        });
        await block.PostAsync(new ScopeMaterializationBarrier(scope, 1));

        var result = await scope.WaitForAcceptanceAsync(TimeSpan.FromMilliseconds(WaitTime));
        Assert.Equal(OmfAcceptanceOutcome.AcceptedWithDrops, result.Outcome);
        Assert.Equal(OmfReasonCode.ItemTooLarge, result.Reason.Code);
        Assert.Empty(bodies);
        Assert.Empty(result.Deliveries);
    }

    /// <summary>Verifies schema chunking drops an oversized container while accepting the remaining container with drops.</summary>
    [Fact]
    public async Task SerializationBlock_OversizedContainer_AcceptedWithDropsWithItemTooLarge()
    {
        using var coordinator = CreateCoordinator();
        await using var scope = CreateScope(coordinator);
        var bodies = new ConcurrentQueue<ISerializedOmfMessage>();
        using var block = CreateSerializationBlock(coordinator, 300, bodies);

        var containers = new[] { new DataStream { Id = "small" }, new DataStream { Id = new string('x', 1000) } };
        coordinator.RecordAdmitted(scope, 2);
        await block.PostAsync(new SchemaMessage(null, containers, null, 0, 2, 0, MessageAction.Default)
        {
            Sidecar = new SchemaScopeSidecar([scope], null, [0, 0], null),
        });
        await block.PostAsync(new ScopeMaterializationBarrier(scope, 1));

        var result = await scope.WaitForAcceptanceAsync(TimeSpan.FromMilliseconds(WaitTime));
        Assert.Equal(OmfAcceptanceOutcome.AcceptedWithDrops, result.Outcome);
        Assert.Equal(OmfReasonCode.ItemTooLarge, result.Reason.Code);
        Assert.Equal(1, Assert.Single(bodies).ItemCount);
        Assert.Equal(OmfDeliveryState.Accepted, Assert.Single(result.Deliveries).State);
    }

    /// <summary>
    /// Verifies that the serialization block closes materialization only after the expected number of materialization barriers arrive.
    /// </summary>
    [Fact]
    public async Task SerializationBlock_MaterializationBarriers_CloseAfterExpectedCount()
    {
        using var coordinator = CreateCoordinator();
        var a = CreateScope(coordinator);
        var bodies = new ConcurrentQueue<ISerializedOmfMessage>();
        using var block = CreateSerializationBlock(coordinator, 10000, bodies);

        var stream = new StreamingDataInstance { Id = "s", Values = [1] };
        coordinator.RecordAdmitted(a, 1);
        block.Post(new InstanceMessage([stream], null, null, null, 1, 1, 0, 0, 0, MessageAction.Default) { Sidecar = new InstanceScopeSidecar([a], [[new ScopeRange(0, 0, 1)]], null, null, null) });
        block.Post(new ScopeMaterializationBarrier(a, 2));
        a.Seal();

        var wait = a.WaitForAcceptanceAsync(TimeSpan.FromMilliseconds(WaitTime));
        await Task.Delay(300);
        Assert.False(wait.IsCompleted);

        block.Post(new ScopeMaterializationBarrier(a, 2));

        Assert.Equal(OmfAcceptanceOutcome.Accepted, (await wait).Outcome);
        await a.DisposeAsync();
    }

    /// <summary>
    /// Verifies that a body registration failure doesn't stop the body from being sent, and the scope is discarded with
    /// <see cref="OmfReasonCode.CountMismatch"/> instead of waiting forever.
    /// </summary>
    [Fact]
    public async Task SerializationBlock_RegisterBodyThrows_BodyStillSentAndScopeDiscarded()
    {
        using var coordinator = CreateCoordinator();
        var a = CreateScope(coordinator);
        var bodies = new ConcurrentQueue<ISerializedOmfMessage>();
        using var block = CreateSerializationBlock(coordinator, 10000, bodies);

        // Clearing the coordinator's body table makes RegisterBody throw; nothing else used by this test reads it.
        var bodiesField = typeof(OmfAwaitableCoordinator).GetField("_bodies", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var originalBodies = bodiesField.GetValue(coordinator);
        bodiesField.SetValue(coordinator, null);
        try
        {
            var stream = new StreamingDataInstance { Id = "s", Values = [1] };
            coordinator.RecordAdmitted(a, 1);
            block.Post(new InstanceMessage([stream], null, null, null, 1, 1, 0, 0, 0, MessageAction.Default) { Sidecar = new InstanceScopeSidecar([a], [[new ScopeRange(0, 0, 1)]], null, null, null) });
            block.Post(new ScopeMaterializationBarrier(a, 1));
            a.Seal();

            var result = await a.WaitForAcceptanceAsync(TimeSpan.FromMilliseconds(WaitTime));

            Assert.Equal(OmfAcceptanceOutcome.Discarded, result.Outcome);
            Assert.Equal(OmfReasonCode.CountMismatch, result.Reason.Code);
            var body = Assert.Single(bodies);
            Assert.Equal(1, body.ItemCount);
            Assert.Null(Assert.IsType<SerializedOmfMessage>(body).SerializedMessageId);
        }
        finally
        {
            bodiesField.SetValue(coordinator, originalBodies);
        }

        await a.DisposeAsync();
    }

    /// <summary>
    /// Verifies that scoped items whose chunk serializes to an empty body are discarded with <see cref="OmfReasonCode.EmptyBody"/>
    /// instead of being dropped silently and later reported as a count mismatch.
    /// </summary>
    [Fact]
    public async Task SerializationBlock_EmptyChunkBody_DiscardsWithEmptyBody()
    {
        using var coordinator = CreateCoordinator();
        var a = CreateScope(coordinator);
        var bodies = new ConcurrentQueue<ISerializedOmfMessage>();

        // The whole message (which is also the streaming data payload) and the instance chunk are oversized, so the block
        // splits down to FlushInChunks, whose chunk then serializes to "[]".
        var serializer = new EmptyAfterSerializer(oversizedCalls: 2);
        using var block = CreateSerializationBlock(coordinator, 300, bodies, serializer);

        var stream = new StreamingDataInstance { Id = "s", Values = [1] };
        coordinator.RecordAdmitted(a, 1);
        block.Post(new InstanceMessage([stream], null, null, null, 1, 1, 0, 0, 0, MessageAction.Default) { Sidecar = new InstanceScopeSidecar([a], [[new ScopeRange(0, 0, 1)]], null, null, null) });
        block.Post(new ScopeMaterializationBarrier(a, 1));
        a.Seal();

        var result = await a.WaitForAcceptanceAsync(TimeSpan.FromMilliseconds(WaitTime));

        Assert.Equal(OmfAcceptanceOutcome.Discarded, result.Outcome);
        Assert.Equal(OmfReasonCode.EmptyBody, result.Reason.Code);
        Assert.Empty(bodies);
        Assert.Equal(3, serializer.Calls);
        await a.DisposeAsync();
    }

    // Stands in for a schema block with nothing buffered: forwards each batch at once.
    private static void DeliverEnvelope(Message message) => ((FlushThenForwardMessage)message).Deliver();

    private static Dictionary<ScopeToken, int> Membership(ScopeSidecar sidecar, ScopeSidecarKind kind, int count)
    {
        Assert.NotNull(sidecar);
        var membership = new Dictionary<ScopeToken, int>();
        sidecar.AddEntries(kind, 0, count, membership);
        return membership;
    }

    private static OmfAwaitableCoordinator CreateCoordinator()
    {
        var coordinator = new OmfAwaitableCoordinator();
        coordinator.SetOmfVersion(OmfVersion.Omf20);
        return coordinator;
    }

    private static OmfAwaitableScopeState CreateScope(OmfAwaitableCoordinator coordinator)
    {
        Assert.True(coordinator.TryCreateScope(new OmfAwaitableScopeOptions(), out var scope));
        return scope;
    }

    private static SerializationBlock CreateSerializationBlock(OmfAwaitableCoordinator coordinator, int maxByteCount, ConcurrentQueue<ISerializedOmfMessage> bodies, ISerializer serializer = null) =>
        new(null, null, maxByteCount, new TestLogger(), -1, serializer ?? new OmfJsonSerializer(), null,
            body =>
            {
                bodies.Enqueue(body);
                if (body is SerializedOmfMessage { SerializedMessageId: { } id })
                {
                    coordinator.RegisterDeliveries(id, [new OmfDeliveryTarget(EndpointId, new Uri("https://example.com/omf"))]);
                    coordinator.RecordDisposition(id, EndpointId, OmfDeliveryState.Accepted, HttpStatusCode.Accepted, null);
                }
            },
            CancellationToken.None,
            OmfVersion.Omf20,
            coordinator);

    private sealed class TestScope : ScopeToken
    {
    }

    /// <summary>
    /// Returns oversized output for the first calls, then the empty JSON array, so a test can reach the empty-body branch.
    /// </summary>
    private sealed class EmptyAfterSerializer(int oversizedCalls) : ISerializer
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public string Format => "json";

        public byte[] Serialize(object objectToBeSerialized) => Next();

        public byte[] Serialize<T>(T objectToBeSerialized) => Next();

        public object Deserialize(byte[] bytes) => throw new NotSupportedException();

        public T Deserialize<T>(byte[] bytes) => throw new NotSupportedException();

        public object Deserialize(string content) => throw new NotSupportedException();

        public T Deserialize<T>(string content) => throw new NotSupportedException();

        private byte[] Next() => Interlocked.Increment(ref _calls) <= oversizedCalls ? new byte[1000] : "[]"u8.ToArray();
    }
}
