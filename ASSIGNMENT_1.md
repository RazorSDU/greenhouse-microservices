# Assignment 1 — Asynchronous Communication

**Project:** A Greenhouse Reconnects After an Outage  
**Scope:** Establish the communication pipeline for subsequent assignments.  
**Source:** Sam Newman, *Building Microservices: Designing Fine-Grained Systems*, 2nd edition.

## 1. Problem statement

How can asynchronous, event-driven communication reduce coupling between producers and consumers in a distributed system?

A greenhouse produces temperature readings that should be available to a consumer. It is not necessary for the sensor to wait until the consumer processes each reading. The goal is to investigate whether the producer and consumer can operate at different times by introducing a message broker, and to understand what dependencies and trade-offs remain.

The investigation deliberately excludes sensor network outages, sensor-side buffering, duplicate suppression, late-reading correction and overload control. These are investigated in Assignments 2 and 3. The first assignment concerns consumer availability only.

## 2. Theoretical part

### 2.1 Synchronous and asynchronous communication

Newman distinguishes blocking synchronous communication from nonblocking asynchronous communication (Chapter 4, pp. 95–101). In a synchronous request-response interaction, the caller waits for the response before continuing along that execution path. This can be appropriate when the next operation requires the result, but it couples the caller to the responsiveness and availability of its dependency.

In asynchronous communication, the sender and recipient can operate independently in time. A message broker can hold accepted messages until a consumer becomes available. The recipient does not need to be reachable at the same moment the sender submits the message (p. 99). This reduces **temporal coupling**, a dependency on two participants being available together.

In the greenhouse, a measurement is useful even if the live consumer is temporarily stopped. The sensor does not require the consumer's processing result before recording or submitting subsequent readings. However, the sensor still uses a synchronous HTTP call to ingestion, and ingestion waits for a publisher confirmation from RabbitMQ. Therefore the design is asynchronous **between publication and consumption**, not necessarily at every network hop. Newman discusses mixing communication styles in Chapter 4 (p. 95).

### 2.2 Event-driven communication

Newman describes an event as information about a fact that has occurred (Chapter 4, pp. 108–110). The publisher does not instruct a particular consumer what to do with that fact. The recipient owns its reaction. This distribution of responsibility can reduce coupling compared with a direct request to a specific downstream service.

A temperature reading represents the fact that a sensor measured a temperature at a particular time. It is not a command to update a dashboard. In this example the consumer prints the reading; the publisher has no knowledge of the printing operation. The broker message is the transport envelope, and the reading is its event payload.

### 2.3 Message brokers and delivery

A message broker is middleware that mediates communication. Newman distinguishes queues, typically used to distribute work within one logical consumer group, from topics, which can fan out to multiple groups (Chapter 5, pp. 135–136). Topics are usually a better semantic match for event broadcasts, but Newman presents this as guidance rather than a universal rule.

This investigation uses one named RabbitMQ queue for one logical consumer. The default AMQP exchange routes readings to that queue. A separate publish/subscribe exchange and multiple subscribers would add no useful experimental capability here. This choice demonstrates asynchronous event delivery, but not fan-out or complete subscriber independence: ingestion knows the queue name.

Newman also describes durable broker storage and warns that delivery guarantees depend on the broker and its configuration (pp. 137–139). The example declares a durable classic queue, marks messages persistent, requests publisher confirmations and uses explicit consumer acknowledgements. These mechanisms give the example a clear acceptance boundary and reduce avoidable message loss in the chosen scenario. They do not establish exactly-once processing. Redelivery after an uncertain failure can still occur; application-level idempotency is deliberately reserved for Assignment 2.

### 2.4 Relationship to other course subjects

Asynchronous messaging supports temporal decoupling, but does not automatically establish all the properties of a microservice architecture. In Chapter 1 (pp. 6–8), Newman emphasizes independently deployable services, explicit stable contracts, and service boundaries that encapsulate business functionality. Here the producer, ingestion and consumer are separately executable programs that share a small wire contract library but no mutable application state. Shared library changes must preserve wire compatibility; sharing source code does not establish independent deployability by itself. The exercise demonstrates relevant principles rather than claiming that a sensor simulator and a console program constitute a complete business-oriented microservice architecture.

The same architecture relates to resilience (a consumer can temporarily be unavailable), eventual consistency (processed readings can lag behind accepted readings), and scalability (the queue can temporarily absorb differing rates). These relations motivate the next assignments without adding their implementation requirements to this one.

## 3. Design and implementation

### 3.1 Architecture

```text
Sensor simulator --HTTP POST--> Ingestion service
                                     |
                               AMQP publish
                                     v
                              RabbitMQ queue
                                     |
                                 AMQP delivery
                                     v
                               Live consumer
                                 (console)
```

The C# solution has three executable projects and one shared class library. The sensor console program alternates between two logical sensor IDs. The ingestion program is an ASP.NET Core Minimal API and the consumer is a console app. Both use the RabbitMQ.Client 7.2.0 NuGet package through the shared library. Ingestion exposes `POST /readings`, validates the JSON contract, and publishes to the queue. It returns HTTP 202 only after the broker confirms publication. This response means the message was accepted by the broker; it does not mean the consumer has processed it. Malformed input receives HTTP 400, and an unconfirmed broker publish receives HTTP 503. The latter does not prove that the broker failed to receive the message, because a confirmation can be lost.

The consumer subscribes to the queue, validates and prints each reading, and acknowledges it after output. In this exercise output is the required processing action; it is not durable business storage. The consumer does not access the sensor or the ingestion service directly.

### 3.2 Event contract

```json
{
  "readingId": "e3468a6c-0141-4a81-a870-40f473baf581",
  "sensorId": "sensor-1",
  "temperatureC": 24.7,
  "recordedAt": "2026-12-07T08:00:00.000Z"
}
```

All four fields are required. The reading ID is a unique UUID for each measurement, the sensor ID identifies its origin, temperature is a finite numeric Celsius value, and recordedAt is an ISO 8601 timestamp with timezone. The identifier and original measurement time travel unchanged through the pipeline. Their later use for duplicate and late-data handling does not require extra functionality in Assignment 1. The consumer prints the unchanged reading as JSON. No processing-lag instrumentation is added until Assignment 3.

### 3.3 Alternatives, assumptions and trade-offs

| Decision | Rationale and limitation |
|---|---|
| Direct synchronous call vs broker | The broker allows consumption to be deferred. It introduces another dependency and delayed processing. |
| Single queue vs topic | One queue fits the single consumer group. A topic would be preferable if independent subscribers needed copies of each reading. |
| HTTP ingestion vs sensors publishing directly | The small HTTP boundary separates sensors from broker details and explicitly satisfies the project brief; it adds one network hop and an availability dependency. |
| C# / .NET 10 + RabbitMQ | ASP.NET Core Minimal API, two console apps and one AMQP client package keep implementation focused. Visual Studio 2026 is the chosen IDE; Newman does not mandate these technologies. |
| Single local broker, reused connection and channel | Ingestion awaits one publisher confirmation at a time; channel access is serialized. Simple and safe for this workload; not a high-throughput benchmark or a high-availability setup. |
| Console output vs persistent database | Printing is enough to observe consumption. A crash can lose local evidence and duplicate output is possible. |

Assumptions: all components are run locally; the broker and ingestion service stay available; only the consumer is deliberately stopped; the workload fits available broker capacity. The sensor stops on an unconfirmed HTTP submission, rather than retrying or buffering automatically. Simulated sensor network outages and overload are outside this first investigation. No production security, deployment automation or broker clustering is claimed.

## 4. Evaluation

### 4.1 Hypothesis and method

If the sensor-to-consumer interaction is asynchronous through the broker, then stopping the consumer should not stop ingestion from accepting readings, provided that ingestion and RabbitMQ remain reachable and the queue has sufficient capacity. When the consumer returns, it should process the accumulated readings.

The test holds the architecture constant and changes only consumer availability. It uses small fixed reading counts and compares application logs with the broker's own queue state. A fresh isolated queue prevents previous messages from contaminating the result. The steps are reproducible using `Test-Assignment1.ps1`; the manual procedure is in `README.md`. This follows Newman's emphasis on performance and robustness testing as meaningful evaluation rather than simply checking functional behaviour (Chapter 9, pp. 301–302).

### 4.2 Acceptance criteria and expected results

| ID | Test | Expected pass criterion | Observed result at delivery |
|---|---|---|---|
| A1 | Consumer online; send 3 readings | 3 accepted, 3 processed, IDs match | Pending real broker run |
| A2 | Stop consumer; send 5 readings | 5 accepted, broker has 5 ready messages and 0 consumers | Pending real broker run |
| A3 | Restart consumer | 5 queued readings processed, queue returns to 0 | Pending real broker run |
| A4 | Reconcile both phases | 8 accepted = 8 processed, identical IDs and payloads, no missing or unexpected repeats | Pending real broker run |
| A5 | Submit six invalid requests | All six return HTTP 400 and the queue remains empty | Pending real broker run |
| Build | Build solution using .NET 10 SDK | Zero build errors | Pending target-machine build |

This C# edition has been prepared and reviewed against RabbitMQ's documented .NET client API, but the authoring environment does not have the .NET SDK, Docker or PowerShell. Compilation, script execution and real-broker acceptance have therefore not been verified. Python-edition test results are not applicable to this implementation. The PowerShell script exercises the real applications, including invalid input handling; it does not separately force the broker publication failure path. No expected values are presented as observed measurements.

### 4.3 Record the integration results after running the supplied test

Run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Test-Assignment1.ps1` with RabbitMQ running. Copy the following from the new `evidence/.../result.json`, not from the expected-results column:

| Observation | Actual value |
|---|---|
| Normal phase: accepted / processed | To be measured |
| Offline-consumer phase: accepted / queued / consumers | To be measured |
| Restart phase: processed / remaining queue | To be measured |
| Total accepted / processed; missing or duplicate/unexpected IDs | To be measured |
| All payloads match; overall test status | To be measured |
| Build status; invalid requests rejected | To be measured |
|  .NET SDK / RabbitMQ versions and evidence path | To be recorded |

Attach the successful result JSON and logs as evidence. If any assertion fails, report that failure, diagnose it and rerun; do not substitute the expected values. For a manual demonstration, screenshots of the queue before and after restart and matching reading IDs in terminal output are sufficient supporting evidence.

## 5. Discussion

The expected outcome is that consumer downtime causes delayed processing rather than blocking sensor submissions. If A1–A4 pass, the experiment demonstrates temporal decoupling in the selected failure scenario: the broker stores messages while the recipient is unavailable, then makes them available upon its return. Comparing reading IDs and payloads also checks that the controlled interruption did not lose or alter accepted readings.

This independence is conditional. The sensor still needs ingestion, ingestion still needs RabbitMQ, and the broker has finite capacity. Introducing a broker shifts some failure and resource concerns rather than removing them. The 202 response also represents a different completion point from downstream processing. During downtime the consumer's view of the greenhouse becomes stale even though ingestion continues accepting new readings.

The test does not prove that the system can tolerate arbitrary crashes, exactly-once delivery, long outages or unbounded load. A consumer interrupted after output but before acknowledging could print a message again after redelivery. A sensor disconnected from ingestion cannot submit its readings at all. These limitations explain why Assignment 2 introduces local buffering, replay and idempotent consumption, while Assignment 3 investigates how queue growth and processing lag are affected by consumer capacity and backpressure.

## 6. Conclusion

Asynchronous event delivery through a message broker is an appropriate design for the greenhouse because consumers do not need to respond to each measurement before the sensor can continue. The design reduces temporal coupling while introducing infrastructure, message delivery and consistency trade-offs. The C# implementation is supplied for Assignment 1; empirical confirmation remains conditional on a successful build and passing the included real-broker acceptance test. Keeping this boundary explicit makes the example suitable for incremental investigation rather than unnecessary product development.

## References

Newman, S. (2021). *Building Microservices: Designing Fine-Grained Systems* (2nd ed.). O'Reilly Media. Printed pages cited: pp. 6–8 (independent deployability and service state); p. 42 (temporal coupling); pp. 95–101 (synchronous and asynchronous interaction); pp. 108–117 (event-driven communication); pp. 135–139 (message brokers); pp. 301–302 (performance and robustness tests). The greenhouse architecture, code and exact acceptance thresholds are applications of these principles, not requirements specified by Newman.

RabbitMQ. *Consumer Acknowledgements and Publisher Confirms*. https://www.rabbitmq.com/docs/confirms — implementation reference for AMQP delivery acknowledgement and publication confirmation.

RabbitMQ. *RabbitMQ tutorial: Work Queues (.NET)*. https://www.rabbitmq.com/tutorials/tutorial-two-dotnet — implementation reference for queue declaration, message persistence and consumer acknowledgements.

RabbitMQ. *Reliable Publishing with Publisher Confirms (.NET)*. https://www.rabbitmq.com/tutorials/tutorial-seven-dotnet — implementation reference for awaiting publication confirmation.

Microsoft. *Install .NET on Windows*. https://learn.microsoft.com/dotnet/core/install/windows — Visual Studio 2026 and .NET 10 setup.
