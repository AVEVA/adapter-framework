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
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using AdapterFramework.Data.Framework.Abstractions.Messages;
using AdapterFramework.Data.Framework.Messages;

namespace AdapterFramework.Data.Framework.DataFlow;

/// <summary>
/// Counts the items a grouping block has batched and decides when the batch is full.
/// </summary>
/// <remarks>
/// Items with each partition key, and the items without one, are flushed as separate messages, so the batch size limits
/// each of them rather than their total. Only the block's worker may change the counts. The batch size may be changed
/// from any thread, so that it applies ahead of messages that are already queued.
/// </remarks>
internal sealed class BatchCounter
{
    private readonly Dictionary<PartitionKey, int> _partitionCounts = [];
    private readonly ILogger _logger;
    private volatile int _maxBatchCount;
    private int _partitionedCount;

    /// <summary>
    /// Initializes a new instance of the <see cref="BatchCounter"/> class.
    /// </summary>
    /// <param name="maxBatchCount">The initial maximum number of items in each message of a batch.</param>
    /// <param name="logger">The logger for batch size changes, or <c>null</c>.</param>
    public BatchCounter(int maxBatchCount, ILogger logger)
    {
        _maxBatchCount = maxBatchCount;
        _logger = logger;
    }

    /// <summary>Gets the maximum number of items in each message of a batch.</summary>
    public int MaxBatchCount => _maxBatchCount;

    /// <summary>Gets the number of items in the batch.</summary>
    public int Count { get; private set; }

    /// <summary>Gets a value indicating whether the items with any partition key, or those without one, fill a message.</summary>
    public bool AnyFull
    {
        get
        {
            if (CountOf(null) >= _maxBatchCount)
            {
                return true;
            }

            foreach (var count in _partitionCounts.Values)
            {
                if (count >= _maxBatchCount)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Applies the batch size of a <see cref="StateMessage"/>. Other messages are ignored.
    /// </summary>
    /// <param name="message">A message that is being posted to the block.</param>
    public void ApplyBatchSize(Message message)
    {
        if (message is StateMessage state)
        {
            InstanceGroupingBlock.LogBatchSizeChanged(_logger, _maxBatchCount, state.BatchCount);
            _maxBatchCount = state.BatchCount;
        }
    }

    /// <summary>
    /// Adds items to the batch.
    /// </summary>
    /// <param name="partitionKey">The partition key of the items, or <c>null</c>.</param>
    /// <param name="count">The number of items.</param>
    public void Add(PartitionKey? partitionKey, int count)
    {
        if (partitionKey is { } key)
        {
            CollectionsMarshal.GetValueRefOrAddDefault(_partitionCounts, key, out _) += count;
            _partitionedCount += count;
        }

        Count += count;
    }

    /// <summary>
    /// Gets a value indicating whether the items with <paramref name="partitionKey"/> fill a message.
    /// </summary>
    /// <param name="partitionKey">The partition key, or <c>null</c> for the items without one.</param>
    /// <returns><c>true</c> if the batch should be flushed.</returns>
    public bool IsFull(PartitionKey? partitionKey) => CountOf(partitionKey) >= _maxBatchCount;

    /// <summary>
    /// Gets a value indicating whether adding <paramref name="count"/> items with <paramref name="partitionKey"/> would overfill a message.
    /// </summary>
    /// <param name="partitionKey">The partition key, or <c>null</c> for the items without one.</param>
    /// <param name="count">The number of items to add.</param>
    /// <returns><c>true</c> if the items must be added in chunks.</returns>
    public bool IsOverLimit(PartitionKey? partitionKey, int count) => CountOf(partitionKey) + count > _maxBatchCount;

    /// <summary>
    /// Removes the items with a partition key, after they were flushed.
    /// </summary>
    public void ClearPartitions()
    {
        Count -= _partitionedCount;
        _partitionedCount = 0;
        _partitionCounts.Clear();
    }

    /// <summary>
    /// Removes all items, after they were flushed.
    /// </summary>
    public void Clear()
    {
        Count = 0;
        _partitionedCount = 0;
        _partitionCounts.Clear();
    }

    private int CountOf(PartitionKey? partitionKey) =>
        partitionKey is { } key ? _partitionCounts.GetValueOrDefault(key) : Count - _partitionedCount;
}
