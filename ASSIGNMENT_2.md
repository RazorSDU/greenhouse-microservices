# Assignment 2 – Resilience and Reliable Message Delivery

## Problem and scope

This assignment investigates how the greenhouse event-driven system handles a temporary loss of connectivity between a sensor and the ingestion service while preserving temperature readings. The system uses the existing Sensor → Ingestion → RabbitMQ → Consumer flow. The experiments assume the sensor, RabbitMQ, and consumer processes remain running during the sensor-to-ingestion outage.

The implementation uses an in-memory sensor buffer and in-memory consumer state. It demonstrates recovery from a temporary network outage, not recovery of local state after a process or machine restart.

## Theory

### Partial failures and recovery

In a distributed system, one component or communication path can fail while other components continue operating. A sensor may be able to generate readings even when it cannot connect to ingestion; that does not mean RabbitMQ or the consumer is unavailable. The sensor therefore retains unconfirmed readings locally and retries after a pause. When connectivity returns, it replays the readings. This recovery depends on the sensor process remaining alive because the buffer is volatile memory.

### Delivery guarantees, retries, and acknowledgements

The sensor removes a reading from its queue only after receiving HTTP 202 from ingestion. Ingestion returns 202 after RabbitMQ confirms publication. This confirms broker acceptance, not consumer processing. RabbitMQ's consumer acknowledgement is a separate step: the consumer acknowledges a message after applying its in-memory handling.

There is an unavoidable uncertainty if ingestion publishes a message but the HTTP response is lost. The sensor cannot tell whether publication succeeded, so it may retry the same reading. This gives retry-based, at-least-once behavior in that failure case and can create duplicate deliveries; it does not provide end-to-end exactly-once delivery. Acknowledgements reduce message loss within their respective boundaries but do not make all component state durable.

### Idempotency and duplicates

Each reading has a stable `ReadingId`. The consumer stores IDs it has handled in an in-memory `HashSet<Guid>`. If an ID is received again, the consumer logs it as a duplicate, acknowledges the RabbitMQ message, and skips applying it again. This makes repeated delivery have one logical effect while the consumer remains alive. The set is not persisted, so a consumer restart forgets prior IDs.

### Ordering and late-arriving data

Message arrival order is not necessarily measurement order. A reading can be delayed or replayed after a newer reading. The consumer keeps a latest reading per sensor and compares parsed `RecordedAt` measurement timestamps. A unique reading older than or equal to the current latest is logged as late and acknowledged without replacing the latest value. A newer reading updates the latest value. The older reading remains a valid historical event; this small example does not persist a full history.

### Eventual consistency and trade-offs

During an outage, the sensor's local queue and the broker/consumer's view can differ. If connectivity returns and retries succeed, the queue drains and the consumer eventually receives the unique readings. This is eventual consistency under the assumptions of a temporary outage, running processes, available broker, and successful replay.

Retries and buffering improve delivery reliability but add state, retry behavior, duplicate handling, and operational complexity. In-memory buffering and deduplication are simple for this experiment but are lost on process restart. Durable storage and durable idempotency records would be needed to cover those crashes. Timestamp-based latest-value updates protect the current value from late events, but do not impose global ordering or guarantee synchronized clocks across sensors.

These concepts extend Assignment 1's asynchronous communication: the sensor publishes through HTTP to ingestion, ingestion publishes to RabbitMQ, and the consumer processes asynchronously. Each boundary has its own confirmation, so the system must account for delayed responses, retries, and duplicate delivery.

## Implementation summary

- **Sensor:** generates readings independently from sending, stores pending readings in a `ConcurrentQueue<Reading>`, and retries the oldest pending reading with a two-second pause when HTTP does not return 202 or the request fails. It dequeues only after HTTP 202. The same reading object—and therefore its ID and original measurement timestamp—is used for retries.
- **Consumer:** uses an in-memory set of reading IDs for duplicate detection and an in-memory map of latest readings by sensor. It compares `RecordedAt` timestamps to avoid allowing late readings to overwrite newer values. Each delivery is acknowledged once after handling.

## Experimental evidence and results

### Assignment 1 regression test

Ran `.\Test-Assignment1.ps1`. To make sure the normal delivery still works, after the changes for assignment 2 was implemented.
```text
PASS A1: normal delivery (3 accepted, 3 processed)
PASS A2: 5 accepted while consumer offline; 5 queued
PASS A3/A4: 5 processed after restart; all 8 IDs and payloads match
PASS A5: six invalid requests rejected; queue unchanged
```

### Sensor-to-ingestion outage and replay

Generated 10 readings with the command:
`dotnet run --project .\Greenhouse.Sensor -- 10 1000`

Tested a temporary outage by stopping the ingestion service to make sure the sensor's readings were buffered and not stopped. After restarting ingestion, the sensor retried and all 10 readings were accepted and processed by the consumer.

| # | Reading ID | Sensor | Temperature (°C) | RecordedAt |
|---:|---|---|---:|---|
| 1 | `3d3375ab-7da6-412b-8a56-3b02f6c43d83` | sensor-1 | 25.3 | `2026-12-14T14:47:39.4020485+00:00` |
| 2 | `0d26460b-c489-4194-bde8-36d2a57aa065` | sensor-2 | 24.2 | `2026-12-14T14:47:40.4199375+00:00` |
| 3 | `85e8e32d-05b5-41e6-90be-fbf4fda7ca49` | sensor-1 | 26.3 | `2026-12-14T14:47:41.4330003+00:00` |
| 4 | `81317197-b020-4638-8fb6-c68ff7c8a123` | sensor-2 | 20.8 | `2026-12-14T14:47:42.4468495+00:00` |
| 5 | `0024a349-9eec-4f07-a966-d97da9aac0f6` | sensor-1 | 27.0 | `2026-12-14T14:47:43.4568714+00:00` |
| 6 | `ad372aae-f8db-41c9-a8ec-a155a32b3b7e` | sensor-2 | 27.2 | `2026-12-14T14:47:44.4657861+00:00` |
| 7 | `0c63218f-f978-4b1d-8b52-a80ac1f97be3` | sensor-1 | 23.5 | `2026-12-14T14:47:45.4726610+00:00` |
| 8 | `a3754fb6-6e03-420c-958e-6f7c186f920c` | sensor-2 | 22.3 | `2026-12-14T14:47:46.4872439+00:00` |
| 9 | `30e0c83f-9b0a-42cc-b87c-924f20ee7700` | sensor-1 | 25.6 | `2026-12-14T14:47:47.4898040+00:00` |
| 10 | `e2d35947-d546-4034-ba2f-f572fe8db465` | sensor-2 | 21.8 | `2026-12-14T14:47:48.4920977+00:00` |

### Duplicate and out-of-order delivery

The consumer was kept running while three readings were submitted for `sensor-test-3` in this order:

1. Newer reading: ID `55555555-5555-4555-8555-555555555555`, 24.5 °C at `2026-12-14T12:05:00Z`.
2. Older reading: ID `66666666-6666-4666-8666-666666666666`, 19.0 °C at `2026-12-14T12:00:00Z`.
3. The newer reading again with the same ID and payload.

Observed consumer output:

```text
LATEST sensor-test-3: 24,5 C at 2026-12-14T12:05:00Z
LATE 66666666-6666-4666-8666-666666666666; latest for sensor-test-3 remains 24,5 C at 2026-12-14T12:05:00Z
DUPLICATE 55555555-5555-4555-8555-555555555555; ignored.
```

**Result:** the newer reading became the latest value; the older unique reading was acknowledged without overwriting it; and the resend of the newer ID was detected and ignored. All three ingestion requests returned `accepted`. The test demonstrates logical duplicate handling and late-reading protection during one consumer process lifetime.

## Conclusion

The experiments demonstrate recovery from a temporary sensor-to-ingestion outage while the sensor remains running, replay of the buffered readings after reconnection, duplicate suppression by reading ID, and protection of a sensor's latest value from older late-arriving data. The implementation uses retry-based delivery and acknowledgements at separate service boundaries, so duplicate deliveries remain possible and are handled idempotently by the consumer. Because the buffer and consumer tracking state are in memory, this implementation does not guarantee recovery across process restarts, durable deduplication, or exactly-once processing.

## Reference

Newman, Sam. *Building Microservices*, 2nd ed., pp. 137–139, 302, 388–389, 399–400, 406–407.