# Scoped Writes (Awaitable Scopes)

A scoped write groups a set of OMF 2.0 writes into one unit of work and lets you wait for their acceptance outcome at the required endpoints.

> **`AcceptedWithDrops` can mean that no data was sent.** If every admitted item is too large, the scope completes as `AcceptedWithDrops` with an empty `Deliveries` collection and no HTTP call for the scope. Treating this outcome as success is an application policy that tolerates loss of some or all admitted items, not a guarantee of endpoint acceptance.

All types are in the `AdapterFramework.Data.Framework.Abstractions.MessageProcessing.Awaitable` namespace.

## Key types

| Type | Purpose |
| --- | --- |
| `IAwaitableMessageProcessor` / `IAwaitableAdapterMessageProcessor` | Creates scopes with `TryCreateAwaitableScope`. |
| `IAwaitableMessageScope` / `IAwaitableAdapterMessageScope` | A scope. It has the same `Write*` methods as the processor that created it, plus `Seal` and `WaitForAcceptanceAsync`. |
| `OmfAwaitableScopeOptions` | Sets `DefaultWaitTimeout` (default 15 minutes) and `FlushOnSeal`. |
| `OmfAcceptanceResult` | Contains `Outcome`, `Deliveries`, `Reason`, and `ObservedAtUtc`. |
| `OmfAcceptanceOutcome` | `Accepted`, `AcceptedWithDrops`, `Rejected`, `Discarded`, `Filtered`, or `TimedOut`. |
| `OmfDeliveryResult` | The state of one body sent to one endpoint, including `EndpointId`, `State`, `LastStatusCode`, `Reason`, and `Receipt`. |
| `OmfOutcomeReason` | Contains a machine-readable `Code` (`OmfReasonCode`) and a `Message`. |

## Choosing a success policy

- **`Accepted`:** No admitted items were dropped, and every required delivery received exact `202 Accepted`. Values removed by filters were never admitted; this does not guarantee that every value originally written was sent, or that destination processing has finished.
- **`AcceptedWithDrops`:** One or more admitted items were dropped with `ItemTooLarge`, and every remaining required delivery received exact `202 Accepted`. There may be no remaining deliveries. `Reason` contains the first oversized-drop reason.
- **`Filtered`:** Nothing was admitted because filters removed every value or the scope had no writes. No endpoint acceptance is implied.

If your application requires acceptance without drops of admitted items, check `result.Outcome == OmfAcceptanceOutcome.Accepted`. Do not group `AcceptedWithDrops` with `Accepted` unless your application explicitly tolerates oversized-item loss. An empty `Deliveries` collection is not evidence that any endpoint accepted data.

The all-oversized case differs from `Discarded` with `NoEndpoints`: oversized items are dropped before a body is dispatched, whereas `NoEndpoints` means a serialized body had no endpoint writers available at dispatch. Other item drops, body drops, and delivery failures are not tolerated by `AcceptedWithDrops`.

## Basic example: loss-tolerant policy

This example deliberately returns `true` for `AcceptedWithDrops` and `Filtered`, including when nothing was sent. Its return value means completion is acceptable to this application, not that any data reached an endpoint. Use the result-handling example below to surface oversized drops.

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using AdapterFramework.Data.Framework.Abstractions.MessageProcessing.Awaitable;

public async Task<bool> WriteBatchAsync(
	IAwaitableAdapterMessageProcessor processor,
	IDataSelectionConfiguration selection,
	IReadOnlyList<MyValue> values,
	CancellationToken cancellationToken)
{
	var options = new OmfAwaitableScopeOptions
	{
		DefaultWaitTimeout = TimeSpan.FromMinutes(2),
		FlushOnSeal = true, // flush grouping blocks on seal for lower latency
	};

	if (!processor.TryCreateAwaitableScope(options, out var scope))
	{
		// The active-scope limit was reached. Retry later or write without a scope.
		return false;
	}

	// Always dispose the scope. It holds an active-scope slot until disposal.
	await using (scope)
	{
		scope.WriteDynamicValues(selection, values);

		// WaitForAcceptanceAsync seals the scope automatically. Later writes throw InvalidOperationException.
		var result = await scope.WaitForAcceptanceAsync(cancellationToken: cancellationToken);

		return result.Outcome switch
		{
			OmfAcceptanceOutcome.Accepted => true,
			OmfAcceptanceOutcome.AcceptedWithDrops => true, // this application tolerates oversized drops, even if nothing was sent
			OmfAcceptanceOutcome.Filtered => true, // filters removed every value, or nothing was written
			_ => false,
		};
	}
}
```

## Handle the result

```csharp
var result = await scope.WaitForAcceptanceAsync(TimeSpan.FromSeconds(30));

switch (result.Outcome)
{
	case OmfAcceptanceOutcome.Accepted:
		break;

	case OmfAcceptanceOutcome.AcceptedWithDrops:
		// Some or all admitted items were dropped; there may have been no HTTP call.
		logger.LogWarning("Scope accepted with oversized drops: {Code} {Message}", result.Reason.Code, result.Reason.Message);
		break;

	case OmfAcceptanceOutcome.TimedOut:
		// Delivery continues. You can wait again on the same scope.
		logger.LogInformation("Still pending: {Code} {Message}", result.Reason?.Code, result.Reason?.Message);
		result = await scope.WaitForAcceptanceAsync(TimeSpan.FromMinutes(5));
		break;

	case OmfAcceptanceOutcome.Rejected:
	case OmfAcceptanceOutcome.Discarded:
		logger.LogWarning("Scope failed: {Code} {Message}", result.Reason.Code, result.Reason.Message);
		foreach (var delivery in result.Deliveries)
		{
			logger.LogWarning(
				"Endpoint {Endpoint} ({Uri}): {State}, last status {Status}, reason {Reason}",
				delivery.EndpointId,
				delivery.TargetUri,
				delivery.State,
				delivery.LastStatusCode,
				delivery.Reason?.Code);
		}

		break;
}
```

> Later releases may add `OmfReasonCode` values. Always handle unknown codes.

For `AcceptedWithDrops`, surface the loss and apply your application's success policy. Retrying unchanged oversized items will not make them fit, and retrying the entire batch can replay deliveries that were already accepted. Address the oversized items rather than blindly retrying the whole scope.

## Seal explicitly and wait later

Call `Seal` when the producer finishes writing, and wait for acceptance somewhere else.

```csharp
if (!processor.TryCreateAwaitableScope(new OmfAwaitableScopeOptions(), out var scope))
{
    throw new InvalidOperationException("Active-scope limit reached.");
}

await using var _ = scope;

scope.WriteTypes(types);
scope.WriteStreams(streams);
scope.WriteDynamicValues(selection, values);

scope.Seal(); // waits for in-flight writes on other threads, and blocks while the pipeline is full

// ... other work ...

var result = await scope.WaitForAcceptanceAsync();
```

## Rules and behavior

- **Supported configurations:** Scopes require OMF 2.0. `TryCreateAwaitableScope` throws `NotSupportedException` for OMF 1.2, for a processor chain that doesn't support scopes, or when hot failover is configured.
- **Partition keys:** Keyed schema writes (types, streams, and schema relationships) and keyed dynamic values are tracked like unkeyed writes.
- **Range deletes:** A scoped range delete counts as one item and follows its body's endpoint decision. `Accepted` means the endpoint returned `202 Accepted` for the delete, not that deletion has finished, so it isn't a safe signal to write replacement values unless the destination processes requests in order. Retries and failover can still replay a delete after later writes. A delete that fails validation throws without being counted; one that the pipeline refuses throws and discards the scope with `PostRejected`.
- **Active-scope limit:** `TryCreateAwaitableScope` returns `false` when the limit is reached. A scope uses a slot until you dispose it, even after its outcome is final. Use `await using`.
- **Waiting never cancels delivery:** A timeout, a cancelled token, or disposal ends only the wait. Data continues to its endpoints.
- **Waits can be repeated:** `TimedOut` isn't final. Call `WaitForAcceptanceAsync` again.
- **Backpressure:** Writes, `Seal`, and the sealing step of `WaitForAcceptanceAsync` can block while the pipeline is full. The timeout and token apply only after sealing finishes.
- **Exceptions from `WaitForAcceptanceAsync`:** It throws `OperationCanceledException` when the token, scope disposal, or framework shutdown cancels the wait. It throws `ObjectDisposedException` when the scope is already disposed.
- **Accepted means exact 202:** Every endpoint writer that's active when a body is dispatched must return `202 Accepted`. Other 2xx statuses report `NonAcceptedSuccess`.
- **Oversized items are tolerated:** An item that still exceeds the configured body limit after splitting is dropped with `ItemTooLarge`. The scope completes as `AcceptedWithDrops` only after sealing, materialization, and exact-202 acceptance of every remaining required delivery. `Reason` contains the first oversized-drop reason. If every admitted item is oversized, the outcome is still `AcceptedWithDrops`, with no deliveries. Other item drops, body drops, and delivery failures retain their original `Discarded` or `Rejected` outcomes.
- **Bodies the endpoint refuses aren't retried:** `400`, `403`, `404` (after the writer re-sends schema), `409`, `413`, `422`, and `501`, and a `500` on static data, end the delivery as `Rejected` with `RejectedByEndpoint` and the status code. The writer then sends the next body.
- **A body that keeps failing is given up:** A writer sends one body at a time, in queue order, and retries a failed body before it sends the next one. A `500` on any body other than static data may be caused by the body's content. When a body has had at least `OmfGiveUpAttempts` `500` answers, and at least `OmfGiveUpDuration` has passed since the first one, the writer stops retrying it. It logs an `Error` once with the message type, endpoint, status, attempts, and body size, ends the delivery as `Rejected` with `RetriesExhausted`, removes the body from the disk buffer so it isn't replayed after a restart, and sends the next body. The body's content isn't logged, and it can't be recovered. Both limits must be reached. The counts are kept in memory and restart when the process restarts.
- **Give-up settings:** Set the limits in the host configuration, for example `appsettings.json`. Invalid values stop the host at startup.

  | Setting | Default | Valid values |
  | --- | --- | --- |
  | `ApplicationSettings:OmfGiveUpAttempts` | `20` | `0` or more. `0` turns giving up off, so every body is retried until it's delivered. |
  | `ApplicationSettings:OmfGiveUpDuration` | `01:00:00` | A `TimeSpan` such as `00:30:00`. Must not be negative. |
- **Giving up on schema drops the data that needs it:** The give-up limits apply to type, container, and other schema bodies too. When the writer gives up on one, later data bodies that reference it get `404 Not Found` and are dropped like any other `404`, so they end as `Rejected`.
- **`413` and `422` are a new response status:** The writer maps them to the new `ResponseStatusEnum.ContentRejected` value. It's appended to the enum, so the existing numeric values don't change.
- **Outages are retried forever:** Network errors, timeouts, `401`, `429`, `502`, `503`, `504`, and every other failure that isn't a `500` don't count toward the give-up limit. These answers mean the endpoint is down or busy, and they would affect every body in the buffer. The writer keeps retrying, so an outage doesn't discard buffered data.
- **An endpoint that answers `500` to everything costs at most one body:** After the writer gives up on a body, it doesn't give up on another one until the endpoint returns a `2xx` for any body, on either the schema or the data queue. If the next body also reaches the limits first, the writer logs a `Warning` once and keeps retrying it, as it does for other outages. A second body with bad content directly behind the first one is also retried until the endpoint accepts a body. A restart allows one more give-up.
- **Retries are visible:** While a body is retried, `WaitForAcceptanceAsync` returns `TimedOut` with reason `Retrying`, and the delivery's `LastStatusCode` shows the last answer.
- **Scopes are in-process:** Scopes don't survive a restart or failover. If hot failover becomes active, new scopes are rejected and unfinished scopes complete as `Discarded` with `AcceptanceTrackingDisabled`. Data delivery still continues. For more information, see [HotFailoverAcceptance.md](HotFailoverAcceptance.md).
