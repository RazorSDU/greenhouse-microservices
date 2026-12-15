# Assignment 3 – Consumer Overload and Backpressure

## 1. Introduction

### 1.1 Problem statement

How does an event-driven system behave when reconnecting producers generate more work than a consumer can process, and how can backpressure influence this?

### 1.2 Scope

Assignment 2 delivered readings from a sensor through the Ingestion service and a durable RabbitMQ queue to a Consumer, with publisher confirms, manual acknowledgements, idempotent processing and at-least-once delivery. Assignment 2 did not examine what happens when the consumer is slower than the producers. This assignment extends the A2 system with:

1. a configurable consumer processing delay,
2. a simple backpressure mechanism that slows replay when a defined queue capacity is reached,
3. measurements of queue depth, processing lag and recovery time,

and uses them to compare four scenarios: normal operation, reconnection burst, sustained overload, and reconnection with backpressure. One extra scenario (sustained overload with backpressure) is added because it shows the limits of backpressure.

Out of scope: multiple consumers, broker clustering, and real network failures. An outage is simulated by the sensor not contacting Ingestion for a fixed time.


## 2. Theory

### 2.1 Throughput, latency and utilisation

A consumer has a service rate (messages processed per second, μ) and producers have an arrival rate (λ). Throughput is the rate at which work is actually completed. Latency is the time one message spends in the system: waiting time plus service time. While λ < μ the queue stays short and latency is close to the service time. When λ approaches or exceeds μ, waiting time dominates, and latency grows even though throughput is at its maximum. A system running at 100% utilisation therefore has no capacity left to absorb variation.

Little's law relates these quantities: the average number of messages in the system equals the arrival rate times the average time spent in the system (L = λ · W) (Little, 1961). We use it later to predict the processing lag that a bounded queue gives.

### 2.2 Bursts versus sustained overload

A burst is a temporary period where λ > μ, followed by a period where λ < μ. A sustained overload is a period where λ > μ with no end in sight. In both cases the backlog grows at roughly (λ − μ) messages per second. The difference is what happens afterwards:

- After a burst, the queue drains at (μ − λ_normal) and the system recovers by itself. The recovery time depends on the size of the backlog and on how much spare capacity the consumer has.
- Under sustained overload the queue never drains. It grows until a resource limit is hit (broker memory or disk), and the latency of every new message keeps increasing.

In this project, a reconnecting sensor produces a burst: all readings buffered during an outage are replayed at once, on top of the normal flow of new readings.

### 2.3 Queue accumulation and resource limits

Asynchronous communication through a broker decouples the producer from the consumer. Newman notes that requests can be buffered in a queue when they cannot be handled quickly enough, so the consumer can take the next request when it is ready instead of being overwhelmed. He also points out that this depends on the queue actually absorbing the requests (Newman, 2021, p. 107). A queue is a finite resource. It uses memory and disk on the broker, and durable queues add disk I/O.

This ties directly to reliable delivery from A1 and A2. Guaranteed delivery means the broker holds undelivered messages in a durable way until they can be delivered (Newman, 2021, p. 137). With publisher confirms, durable queues and manual acknowledgements, overload does not cause message loss. It shows up as growing queue depth and processing lag. Reliability therefore moves the overload problem from "lost data" to "late data".

#### 2.3.1 Resource contention, resilience and scalability

**Resource contention.** Producers and consumers share finite resources: processing time in the consumer, memory and disk in the broker, and the network. When messages arrive faster than they can be processed, the work competes for these resources. In our system there are two contention points. The single consumer (prefetch 1) is the bottleneck for processing, and the lock around publishing in Ingestion serialises access to the queue. Many sensors reconnecting at the same time would compete for both.

**Resilience.** Resilience is the ability to keep working, and to recover, under stress or failure. Asynchronous communication gives a basic form of it: a slow or unavailable consumer does not break the producer, because the broker holds the messages (Newman, 2021, p. 137). This resilience has limits, because the queue itself is a finite resource. Newman's stability patterns (time-outs, retries, bulkheads and circuit breakers, pp. 397-404) protect resources when they become constrained. Two of them matter here: retries need a delay, since immediately retrying against an overloaded service makes the overload worse (p. 400), and rejecting requests (load shedding) can keep a system from being overwhelmed (p. 401). Our backpressure uses both ideas: Ingestion rejects with 429, and the sensor waits before retrying. A reconnecting sensor must not retry in a tight loop, because that would turn the reconnection into a retry storm.

**Scalability.** Scalability is the ability to handle more load by adding resources. For a queue-based consumer the natural form is horizontal duplication through the competing consumers pattern: several instances read from the same queue and compete for messages, so throughput grows with the number of instances (Newman, 2021, pp. 135-136, 422-424). It is not free. Scaling one part of a system can move the bottleneck or create a weakness elsewhere, and a suspected bottleneck should be confirmed by measurement before it is scaled (p. 434). Several consumers also affect ordering and make the idempotent processing from A2 more important. This assignment uses a single consumer so that the effect of one fixed service rate is easy to measure. Scaling out is discussed as an alternative in sections 2.8 and 6.

### 2.4 Why buffering absorbs bursts but cannot solve sustained overload

A buffer trades time for capacity: it lets work wait until the consumer has spare capacity. This works for a burst, because spare capacity exists after the burst. It cannot work under sustained overload, because the spare capacity never appears. The buffer only postpones the problem, while consuming more and more resources and increasing latency. The only ways out are to reduce the incoming work, to increase the processing capacity, or to accept that data is dropped or sampled.

### 2.5 Backpressure and throttling

Backpressure means that an overloaded consumer (or the system in front of it) signals the producer to slow down, so that the queue stays bounded. Related mechanisms:

- Throttling limits the rate at which work is accepted.
- Load shedding rejects requests under certain conditions so that resources do not become even more saturated. Newman describes this as sometimes being the best way to stop an important system from being overwhelmed (Newman, 2021, p. 401).
- Retry with delay: if a failure was caused by load, immediately retrying makes it worse, so a delay before retrying is needed (Newman, 2021, p. 400).

In our implementation, the ingestion service rejects a reading with HTTP 429 when the queue has reached a defined capacity. The sensor keeps the reading in its own buffer and retries after a fixed backoff. Backpressure does not remove the backlog. It moves the waiting from the broker to the producer, where it is bounded by the producer's own resources.

### 2.6 Processing lag, data freshness and the effect on consumers

Two delays must be kept apart:

- Processing lag: the time from publication of a message to completed processing. This is what the queue and consumer control.
- Age (total delay): the time from when the temperature was recorded to completed processing. Age = time in the sensor buffer + processing lag.

Backpressure can reduce the lag, but if the consumer is the bottleneck, the total age of the data is still determined by how fast the consumer can work through all the messages. Freshness is only improved by more capacity or by dropping old readings.

### 2.7 Monitoring and observability

Newman distinguishes monitoring (an activity: we look at the system) from observability (a property: how well we can understand the internal state of the system from its external outputs) (Newman, 2021, pp. 309–310). To reason about overload we need outputs that expose it. In this assignment these are queue depth, processing lag, age, number of throttled requests and recovery time. Metrics over time also support capacity planning: they show when we are approaching a limit (Newman, 2021, p. 321). Newman also recommends verifying a suspected bottleneck experimentally, with a baseline measurement, a change, and a new measurement (Newman, 2021, p. 434). This is the method used in section 5.

### 2.8 Trade-offs

| Strategy | Effect on queue | Effect on lag | Effect on data freshness | Cost / risk |
|---|---|---|---|---|
| Buffering only | Grows with the overload | Grows with the queue | Worsens | Broker resources exhausted under sustained overload |
| Backpressure / throttling | Bounded by the capacity | Bounded | Unchanged if the consumer is the bottleneck | Producer must buffer; its buffer may grow or overflow |
| Increase capacity (more consumers) | Shrinks faster | Shrinks | Improves | Cost, ordering and idempotency concerns (competing consumers, Newman, 2021, pp. 135–136, 423–424) |
| Drop or sample data | Bounded | Bounded | Improves for retained data | Data loss, so not acceptable where every reading matters |

### 2.9 Hypotheses for the experiments

From the theory we expect that (1) a burst gives a temporary peak in queue depth and lag that disappears, (2) a sustained overload gives queue depth and lag that grow without bound, (3) backpressure keeps the queue at the defined capacity with lag of about capacity × service time (Little's law), and (4) backpressure will not shorten the recovery time or the age of the data when the consumer is the bottleneck.



## 3. Design

### 3.1 Architecture

```mermaid
flowchart LR
    S["Sensor<br/>FIFO buffer"] -- "HTTP POST /readings" --> I["Ingestion<br/>checks queue depth,<br/>publisher confirms"]
    I -- "AMQP publish<br/>header x-published-at-ms" --> Q[("RabbitMQ<br/>durable queue")]
    Q -- "prefetch 1, manual ack" --> C["Consumer<br/>configurable delay"]
    I -. "HTTP 429 when depth >= capacity" .-> S
    C --> M1[/"messages.csv"/]
    C --> M2[/"depth.csv (every 250 ms)"/]
    S --> M3[/"sensor.csv"/]
```

The data path is unchanged from A2. The additions are the 429 feedback from Ingestion to the sensor, the timestamp header, and the three measurement files.

### 3.2 Backpressure design

- **Where the decision is made.** Ingestion checks the queue depth (`messages_ready`, via a passive queue declare) before publishing. If the depth is at or above `GREENHOUSE_QUEUE_CAPACITY`, Ingestion returns HTTP 429 and does not publish.
- **Check inside the publish lock.** The check and the publish happen inside the same lock (`publishGate`), so two concurrent requests cannot both pass the check and exceed the capacity (a check-then-act race).
- **429 versus 503.** 429 means "overloaded, slow down, the reading is fine". 503 means "failure". The sensor treats them differently: 429 only triggers a backoff, and the reading stays in the sensor's buffer.
- **Reaction in the sensor.** On 429 the sensor keeps the reading at the head of its FIFO buffer and waits `GREENHOUSE_THROTTLE_BACKOFF_MS` (500 ms) before retrying. Order is preserved and no reading is lost.
- **Effect.** The replay rate is bounded by roughly the capacity divided by the backoff, and the queue is kept at the capacity.
- **Why not backpressure inside the consumer?** The consumer already limits itself through prefetch 1. The problem is the queue growing in front of it, so the decision belongs at the entry to the queue.

### 3.3 Measurement definitions

All timestamps are Unix milliseconds from the same machine, so they are directly comparable.

| Metric | Definition |
|---|---|
| Processing lag | T_completed − T_published |
| Age (total delay) | T_completed − RecordedAt |
| Sensor buffer time | T_published − RecordedAt |
| Relation | age = sensor buffer time + processing lag |
| Queue depth | `messages_ready`, sampled every 250 ms |
| Sensor buffer size | readings waiting in the sensor, sampled every 250 ms |
| Recovery time | From reconnect (or end of generation in scenarios without an outage) until queue depth ≤ 1 |
| Throttled (429) | Number of rejected attempts, not number of messages |

`T_published` is set by Ingestion when it publishes and is carried as the AMQP header `x-published-at-ms`. It is not part of the shared `Reading` contract. `T_completed` is taken after the acknowledgement.

### 3.4 Configuration

| Environment variable | Meaning | Default |
|---|---|---|
| `GREENHOUSE_PROCESSING_DELAY_MS` | Artificial consumer processing delay per message | 0 |
| `GREENHOUSE_QUEUE_CAPACITY` | Queue capacity for backpressure (0 = backpressure off) | 0 |
| `GREENHOUSE_OUTAGE_MS` | Sensor does not contact Ingestion for this long after start | 0 |
| `GREENHOUSE_THROTTLE_BACKOFF_MS` | Sensor wait after a 429 | 500 |
| `GREENHOUSE_METRICS_DIR` | Directory where the CSV files are written | – |

## 4. Implementation

| File | Change |
|---|---|
| `Greenhouse.Shared/Settings.cs` | New settings above, the header name `x-published-at-ms`, and `NowMs()` |
| `Greenhouse.Ingestion/Program.cs` | Capacity check with 429 inside `publishGate`, timestamp header on publish, startup log of the capacity |
| `Greenhouse.Consumer/Program.cs` | Optional delay before processing, `messages.csv`, and a background sampler (own channel) that writes `depth.csv` |
| `Greenhouse.Sensor/Program.cs` | `/health` warm-up request, outage simulation, 429 handling with backoff, `sensor.csv` with sample rows and the events START, RECONNECTED, DRAINED and END |
| `Run-Assignment3.ps1` | Builds the solution, runs one scenario with a unique queue, collects the evidence, restores environment variables and deletes the queue |

Notes:

- The consumer delay is applied before the idempotency (dedup) check, so every delivered message costs the same time, including redeliveries.
- The depth sampler uses a separate channel so that sampling never interferes with message processing.
- The warm-up request to `/health` removes the slow first request (TCP connect and JIT) from the measurements.

### 4.1 How to run

Prerequisite: RabbitMQ from `compose.yaml` is running (`docker compose up -d rabbitmq`).

```powershell
powershell -ExecutionPolicy Bypass -File .\Run-Assignment3.ps1 -Scenario normal
powershell -ExecutionPolicy Bypass -File .\Run-Assignment3.ps1 -Scenario burst
powershell -ExecutionPolicy Bypass -File .\Run-Assignment3.ps1 -Scenario sustained
powershell -ExecutionPolicy Bypass -File .\Run-Assignment3.ps1 -Scenario backpressure
powershell -ExecutionPolicy Bypass -File .\Run-Assignment3.ps1 -Scenario sustained-bp
```

Each run writes `evidence\a3\<scenario>-<timestamp>\` with `messages.csv`, `depth.csv`, `sensor.csv`, `scenario.json` and the service logs.

## 5. Experiments and results

### 5.1 Incremental verification

Before the scenarios, the mechanism was verified in three small tests:

1. **Capacity 3, no consumer running.** The first 3 readings were accepted and every following attempt returned HTTP 429. The queue stops at the capacity.
2. **30 readings, consumer delay 200 ms.** All 30 were processed. The processing lag grew from 293 ms to 4961 ms and the maximum queue depth was 23, which shows that the delay creates a backlog.
3. **3 s outage, capacity 5, delay 100 ms, 40 readings.** Maximum queue depth 5, 7 throttled attempts, all 40 delivered, recovery about 3.9 s.

### 5.2 Scenarios

| Scenario | Readings | Interval (ms) | Outage (ms) | Consumer delay (ms) | Capacity |
|---|---|---|---|---|---|
| 1 Normal | 60 | 100 | 0 | 50 | off |
| 2 Reconnection burst | 300 | 100 | 20000 | 50 | off |
| 3 Sustained overload | 600 | 25 | 0 | 50 | off |
| 4 Reconnection + backpressure | 300 | 100 | 20000 | 50 | 20 |
| Extra: sustained + backpressure | 600 | 25 | 0 | 50 | 20 |

**Measured rates.** The nominal delay of 50 ms and interval of 25 or 100 ms are not what the system achieved. On Windows the timer resolution is about 15.6 ms, so `Task.Delay(50)` takes about 62 ms. The measured consumer service rate was therefore about 16.1 messages/s instead of 20/s, and the measured sensor rate in the normal scenario was 9.4/s instead of 10/s. All analysis uses the measured rates. The arrival rate below is the average publish rate over the publishing window.

### 5.3 Results

| Scenario | Arrival/s | Service/s | Max queue depth | Max sensor buffer | Throttled | Lag mean / p95 / max (s) | Age mean / max (s) | Recovery (s) |
|---|---|---|---|---|---|---|---|---|
| 1 Normal | 9.4 | 9.4 | 1 | 1 | 0 | 0.07 / 0.11 / 0.21 | 0.12 / 0.28 | 0.2 |
| 2 Burst | 24.1 | 16.1 | 181 | 183 | 0 | 6.80 / 10.88 / 11.30 | 13.23 / 20.22 | 18.9 |
| 3 Sustained | 32.3 | 16.1 | 301 | 4 | 0 | 9.46 / 17.82 / 18.76 | 9.51 / 18.83 | 18.9 |
| 4 Burst + backpressure | 17.1 | 16.1 | 20 | 183 | 32 | 1.02 / 1.27 / 1.30 | 13.27 / 20.26 | 18.9 |
| Extra: sustained + backpressure | 16.5 | 16.1 | 20 | 289 | 65 | 1.02 / 1.27 / 1.30 | 9.52 / 18.81 | 18.8 |

In all runs every reading was delivered exactly once to the processed state (unique IDs equal to the number of readings, no loss, no duplicates, outcome `LATEST` for all).

Recovery is measured from the reconnect in the scenarios with an outage, and from the end of generation in the others (the sensor stops sending at that point, but the queue is not yet empty).

### 5.4 Observations

**Scenario 1 – normal.** Arrival and service rates match, the queue never exceeds 1 and lag is about 70 ms, which is essentially the processing time. This is the baseline.

**Scenario 2 – reconnection burst.** The sensor buffered 184 readings during the 20 s outage. At reconnect they were sent in under a second, and the queue jumped to a peak of 181 (Figure 1). The consumer can only process 16.1 messages/s, so the last message of the burst waited 11.3 s (Figure 2). The queue then drained by itself. The system recovered, but data was processed late and the broker had to hold the whole burst.

**Scenario 3 – sustained overload.** The arrival rate (32.3/s) is twice the service rate (16.1/s). Queue depth grows linearly, by about 16 messages/s, to a peak of 301, and the lag of each new message is larger than the one before it, up to 18.8 s (Figures 1 and 2). The queue only drains after the sensor stops. If the input had continued, the queue would have continued to grow. This is the case that buffering cannot solve.

**Scenario 4 – reconnection with backpressure.** The queue stays at the capacity of 20 and the lag stays between about 1.0 and 1.3 s, instead of up to 11.3 s (Figures 1 and 2). This matches Little's law: the mean queue depth while the consumer was busy was about 15.5, and 15.5 × 62 ms ≈ 0.96 s, close to the measured mean lag of 1.02 s. At capacity, 20 × 62 ms ≈ 1.24 s, close to the maximum of 1.30 s. The 32 throttled attempts are rejected tries, not lost readings.

**Backpressure moves the backlog but does not remove it.** In scenario 4 the sensor buffer peaked at 183, the same as in scenario 2. The waiting moved from RabbitMQ to the sensor (Figure 3). Because the consumer is the bottleneck, recovery time (18.9 s in both) and the age of the data (mean 13.23 s versus 13.27 s) are essentially unchanged. Figure 4 shows this: the total age is the same, but the share that is processing lag (blue) shrinks and the share that is sensor buffer time (orange) grows.

**Extra – sustained overload with backpressure.** The queue is again bounded at 20 and lag at 1.3 s, but the sensor buffer grows to 289 readings. Backpressure turned a growing queue in the broker into a growing buffer at the producer. A real sensor has limited memory, so in this situation it would eventually have to drop readings.

### 5.5 Figures

> **Reproducing the figures.** The figures are plotted from the CSV files in `evidence/a3/` by `scripts/plot_assignment3.py` and written to `docs/a3/` together with `a3-summary.csv`. From the repository root:
>
> ```powershell
> py -m pip install -r scripts\requirements.txt
> py scripts\plot_assignment3.py
> ```

![Queue depth](docs/a3/fig1_queue_depth.png)
*Figure 1 – Queue depth in RabbitMQ in the four scenarios.*

![Processing lag](docs/a3/fig2_processing_lag.png)
*Figure 2 – Processing lag per message (publication to completed processing).*

![Queue versus sensor buffer](docs/a3/fig3_queue_vs_sensor_buffer.png)
*Figure 3 – Backpressure moves the backlog from the queue into the sensor buffer.*

![Age versus lag](docs/a3/fig4_age_vs_lag.png)
*Figure 4 – Total delay since the temperature was recorded = sensor buffer time + processing lag.*

## 6. Discussion

**Against the hypotheses (section 2.9).**
(1) Confirmed: the burst gave a temporary peak in queue depth and lag that disappeared without intervention.
(2) Confirmed: under sustained overload depth and lag grew linearly for as long as the input lasted.
(3) Confirmed: backpressure bounded the queue at the capacity and the lag at about capacity × service time.
(4) Confirmed: recovery time and data age were unchanged.

**What backpressure is good for.** It protects the broker (bounded memory and disk), keeps the consumer's latency predictable, and makes the overload visible at the edge of the system (429 and a growing producer buffer) instead of hiding it in a queue. For consumers that care about the lag of what is already in the system, this is valuable.

**What it does not do.** It does not make the data fresher. If freshness matters, the options are more capacity (competing consumers on the same queue, Newman 2021, pp. 135–136, 423–424), or a policy that drops or samples old readings, for example keeping only the latest reading per sensor. Both have costs: competing consumers weaken ordering and make idempotency more important, and dropping data is only acceptable if not every reading matters.

**Choosing the capacity.** The capacity is a trade-off. A low capacity gives low lag but makes the producer wait sooner and gives less room to absorb short bursts. A high capacity absorbs larger bursts but allows a longer lag (lag ≈ capacity × service time). With a capacity of 20 and 62 ms per message, the worst-case lag is about 1.3 s.

**Limitations.**
- Each scenario was run once, so there is no variance estimate. The results are consistent with theory, but small differences (for example 13.23 s versus 13.27 s) should not be interpreted.
- Everything runs on one Windows machine. Timestamps are comparable, but the timer resolution changes the nominal rates, so rates must be measured.
- The outage is simulated and not a real network failure.
- The capacity check uses `messages_ready`, which excludes the one unacknowledged message (prefetch 1), so the queue can hold capacity + 1 in total.
- Depth is sampled every 250 ms, so very short peaks can be missed. The sensor buffer peak (183) and the number of readings pending at reconnect (184) differ by one for the same reason.
- There is head-of-line blocking: one slow message delays all behind it, because there is one consumer with prefetch 1.
- The consumer delay is artificial. A real consumer would also vary in processing time.

**What would be needed in production.** Alerts on lag and queue depth, autoscaling of consumers based on lag, a bounded sensor buffer with a defined drop policy, and a retry policy with jitter in the sensor so reconnecting sensors do not all retry at the same moment.

## 7. Conclusion

When reconnecting producers send more work than the consumer can process, the buffered queue absorbs a burst but at the price of high processing lag (11.3 s at worst here) and a large backlog in the broker. Under sustained overload the queue and the lag grow for as long as the overload lasts, so buffering alone cannot solve it. A simple backpressure mechanism (HTTP 429 at a defined queue capacity, with the reading kept in the producer's buffer) bounded the queue at 20 and the lag at 1.3 s, in line with Little's law. It did not shorten recovery or improve data freshness, because the consumer was the bottleneck: the waiting only moved from the queue to the producer. Improving freshness requires more processing capacity or a policy for dropping data, and the choice between limiting incoming work, increasing capacity and accepting stale or dropped data depends on what the data is used for.

## References

- Newman, S. (2021). *Building Microservices*, 2nd ed. O'Reilly. Page numbers refer to the printed edition.
- Little, J. D. C. (1961). A Proof for the Queuing Formula: L = λW. *Operations Research*, 9(3).
- Assignment 1 and Assignment 2 of this project (`ASSIGNMENT_1.md`, `ASSIGNMENT_2.md`).