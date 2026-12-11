# Assignment 2 – Resilience and Reliable Message Delivery

## Starting point

Continue the existing Assignment 1 C# / .NET 10 solution on branch `assignment-2`. Keep the `assignment-1` tag unchanged. Run the existing README setup and `Test-Assignment1.ps1` before changing the code; record the actual result. If it fails, diagnose it rather than assuming a passing baseline.

## Problem statement

How can an event-driven system recover from a temporary network outage while maintaining correct processing of temperature readings?

## Scope

Keep the same three running applications and RabbitMQ broker. No database or dashboard is required. Assume a temporary sensor-to-ingestion connectivity failure, with the sensor and consumer processes kept alive. In-memory state does not survive process termination.

| Project | Expected change |
|---|---|
| Greenhouse.Sensor | Keep generating readings when ingestion cannot be reached; retain unconfirmed readings in a small local in-memory buffer; replay after reconnection with the original ID and timestamp. Remove a reading only after HTTP 202. Use a simple paced retry rather than a tight loop. |
| Greenhouse.Ingestion | Preserve the existing endpoint and broker-confirmed HTTP 202 semantics; change only if necessary for the experiment. |
| Greenhouse.Consumer | Detect duplicate reading IDs using an in-memory collection; acknowledge after the required processing; maintain the latest reading per sensor by measurement timestamp, not arrival order. |
| Greenhouse.Shared | Reuse the existing reading contract. |

## Acceptance criteria

1. Normal delivery still works. Run the Assignment 1 acceptance checks or equivalent regression checks and record any adaptations needed for the new semantics.
2. During a simulated sensor-to-ingestion outage, readings continue to be generated and the local buffer grows. RabbitMQ and the consumer remain running.
3. After reconnection, all generated unique reading IDs reach the consumer (after the buffer drains). Original timestamps and payloads are preserved.
4. Resending a reading with its original ID produces only one logical processed reading. Duplicate messages may still be received and acknowledged.
5. Deliberately submit an older reading after a newer reading for the same sensor. The historical reading is accepted as unique, but the latest temperature is not overwritten.

Record the actual IDs/counts and observations in `ASSIGNMENT_2.md`. Explain the failure model, acknowledgement uncertainty, idempotency, ordering and eventual consistency. Do not claim exactly-once delivery or crash durability. Relevant literature: Sam Newman, *Building Microservices*, 2nd ed., pp. 137–139, 302, 388–389, 399–400, 406–407.

## Reserved for Assignment 3

No capacity-driven replay throttling/backpressure, artificial consumer delay, overload or burst performance experiments, or processing-lag measurements. A short retry pause for unavailable ingestion is a reliability measure, not the Assignment 3 backpressure mechanism.

## Deliverable

Updated code, minimal run/test instructions, and `ASSIGNMENT_2.md` with theory, design trade-offs, actual experimental results and conclusion. Push to `assignment-2` and open a pull request into `main`. Preserve the Assignment 1 report and tag.
