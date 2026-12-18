# Greenhouse Microservices

**System Integration — A greenhouse reconnects after an outage**

A focused educational example of event-driven communication in C# and RabbitMQ. Simulated temperature sensors continue recording while disconnected, replay their buffered readings on reconnection, and send data to a live console consumer. The project investigates reliable message delivery, duplicates, late data, bursts and backpressure rather than building a complete greenhouse management system.

## Assignments

The three assignments build on the same implementation. Read the individual reports for theory, design decisions, experiments and conclusions.

| Assignment | Investigation |
| --- | --- |
| [1 — Asynchronous Communication](ASSIGNMENT_1.md) | Message brokering, temporal decoupling and consumer downtime |
| [2 — Resilience and Reliable Message Delivery](ASSIGNMENT_2.md) | Sensor-side buffering and replay, retries, idempotency and late readings |
| [3 — Consumer Overload and Backpressure](ASSIGNMENT_3.md) | Reconnection bursts, sustained overload, queue depth, processing lag and recovery |

## Architecture

```mermaid
flowchart LR
    S["Sensor simulator<br/>In-memory FIFO buffer"]
    I["Ingestion<br/>ASP.NET Core API"]
    Q["RabbitMQ<br/>Reading queue"]
    C["Live console consumer<br/>Deduplication and latest reading"]
    S -->|"HTTP POST /readings"| I
    I -->|"AMQP publish"| Q
    Q -->|"AMQP delivery"| C
    I -.->|"202 Accepted / 429 Too Many Requests"| S
```

- [Greenhouse.Sensor](Greenhouse.Sensor/) generates readings for two logical sensors independently of sending them. Pending readings retain their original ID and timestamp until ingestion returns HTTP 202.
- [Greenhouse.Ingestion](Greenhouse.Ingestion/) validates the JSON contract and publishes to RabbitMQ with publisher confirmations. HTTP 202 means the broker accepted the message, not that the consumer has processed it. When backpressure is enabled and the ready-message limit is reached, ingestion returns HTTP 429; the sensor retains the reading and retries after a pause.
- [Greenhouse.Consumer](Greenhouse.Consumer/) processes and acknowledges messages, suppresses duplicate effects using reading IDs, and prevents late readings from replacing a newer temperature for the same sensor. It can simulate slow processing and write CSV metrics.
- [Greenhouse.Shared](Greenhouse.Shared/) contains the reading contract and configuration, not an additional running service.

No database or graphical dashboard is required. Buffering and consumer tracking state are in memory.

## Getting started (Windows)

### Prerequisites

- Visual Studio 2026 with the ASP.NET and web development workload, or the .NET 10 SDK.
- Docker Desktop running with Linux containers and Docker Compose.
- Windows PowerShell or PowerShell 7.
- Git for cloning. Python is optional and only needed to regenerate the experiment figures.

### 1. Clone and build

Run the following in PowerShell:

```powershell
git clone https://github.com/RazorSDU/greenhouse-microservices.git
Set-Location .\greenhouse-microservices
dotnet restore Greenhouse.slnx
dotnet build Greenhouse.slnx
```

Alternatively, open `Greenhouse.slnx` in Visual Studio 2026 and select **Build → Build Solution**. The RabbitMQ.Client NuGet package is restored automatically.

### 2. Start RabbitMQ

```powershell
docker compose up -d --wait
docker compose ps
docker compose exec rabbitmq rabbitmq-diagnostics -q ping
```

Management UI: [http://localhost:15672](http://localhost:15672), user `greenhouse`, password `greenhouse-local`. These are local demonstration credentials, and the Compose ports are bound to loopback only.

### 3. Run a manual demonstration

Open three PowerShell terminals in the repository root. Start them in this order, using the default configuration (no custom GREENHOUSE environment variables).

**Terminal 1 — ingestion**

```powershell
dotnet run --project .\Greenhouse.Ingestion --no-build --no-launch-profile
```

Wait until ingestion is listening on `http://127.0.0.1:8000`. From another terminal, `Invoke-RestMethod http://127.0.0.1:8000/health` should return `ready`.

**Terminal 2 — consumer**

```powershell
dotnet run --project .\Greenhouse.Consumer --no-build
```

Wait for `READY greenhouse.readings`.

**Terminal 3 — sensor simulator**

```powershell
dotnet run --project .\Greenhouse.Sensor --no-build -- 10 1000
```

The arguments are the total number of readings and the interval in milliseconds. Observe `GENERATED` and `ACCEPTED` in the sensor console and `LATEST` / `PROCESSED` in the consumer console.

Use the management UI or the following command to inspect the queue:

```powershell
docker compose exec rabbitmq rabbitmqctl list_queues name messages_ready messages_unacknowledged consumers
```

For the outage demonstration, keep RabbitMQ and the consumer running, stop ingestion with Ctrl+C, and start the sensor again. The sensor continues generating and buffering readings. Restart ingestion using the same command; the sensor retries and drains its buffer. See [Assignment 2](ASSIGNMENT_2.md#experimental-evidence-and-results) for the documented outage, duplicate and out-of-order tests. The deterministic Assignment 3 outage is also available through the experiment runner below.

## Tests and experiments

Stop the manually started applications before running the scripts. Keep Docker Desktop running and leave port 18000 free. Run commands from the repository root. Both scripts use separate test queues so that the manual demo queue is not part of their measurements.

### Assignment 1 — regression test

Start RabbitMQ first, then run:

```powershell
docker compose up -d --wait
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Test-Assignment1.ps1
```

The test builds the solution, verifies three normal readings, accepts five more while the consumer is stopped, checks delivery and queue state after restart, compares all eight IDs and payloads, and rejects six invalid HTTP requests. Check the generated `evidence/run-*/result.json` and logs. A successful run reports PASS for A1–A5.

The completed regression run is documented in [Assignment 2](ASSIGNMENT_2.md#assignment-1-regression-test).

### Assignment 3 — performance scenarios

The experiment runner starts the broker, builds the solution, applies scenario-specific configuration, starts the three applications, and collects CSV data. Run each scenario separately:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Run-Assignment3.ps1 -Scenario normal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Run-Assignment3.ps1 -Scenario burst
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Run-Assignment3.ps1 -Scenario sustained
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Run-Assignment3.ps1 -Scenario backpressure
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Run-Assignment3.ps1 -Scenario sustained-bp
```

| Scenario | Readings | Interval (ms) | Simulated outage (s) | Consumer delay (ms) | Ready-message limit |
| --- | ---: | ---: | ---: | ---: | ---: |
| `normal` | 60 | 100 | 0 | 50 | Off |
| `burst` | 300 | 100 | 20 | 50 | Off |
| `sustained` | 600 | 25 | 0 | 50 | Off |
| `backpressure` | 300 | 100 | 20 | 50 | 20 |
| `sustained-bp` | 600 | 25 | 0 | 50 | 20 |

The values are nominal experiment settings; actual throughput is measured. Each run saves its readings, sampled queue depth, sensor buffer data, configuration and logs under `evidence/a3/<scenario>-<timestamp>/`. The runner removes its own test queue afterwards. Inspect the CSV files to verify the unique reading count and the measured queue/lag behaviour.

The execution policy option in the examples applies only to the new PowerShell process. Review the scripts before running them.

### Optional: configuration for manual experiments

The scenario runner sets these automatically. For a manual run, set the relevant environment variable in the PowerShell terminal **before** starting the corresponding application.

| Environment variable | Default | Application / purpose |
| --- | --- | --- |
| `GREENHOUSE_QUEUE` | `greenhouse.readings` | Same queue in all applications |
| `GREENHOUSE_URL` | `http://127.0.0.1:8000` | Same URL in sensor and ingestion |
| `GREENHOUSE_OUTAGE_MS` | `0` | Sensor: simulated outage duration |
| `GREENHOUSE_QUEUE_CAPACITY` | `0` | Ingestion: ready-message limit; 0 disables backpressure |
| `GREENHOUSE_PROCESSING_DELAY_MS` | `0` | Consumer: artificial processing delay |
| `GREENHOUSE_THROTTLE_BACKOFF_MS` | `500` | Sensor: pause after HTTP 429 |
| `GREENHOUSE_METRICS_DIR` | Not set | Sensor and consumer: optional CSV output directory |

## Results

The following values come from the recorded Assignment 3 runs, not from theoretical estimates.

| Scenario | Unique readings | Peak ready queue | Mean processing lag (s) |
| --- | ---: | ---: | ---: |
| Normal | 60/60 | 1 | 0.07 |
| Reconnection burst | 300/300 | 181 | 6.80 |
| Sustained overload | 600/600 | 301 | 9.46 |
| Burst + backpressure | 300/300 | 20 | 1.02 |
| Sustained + backpressure | 600/600 | 20 | 1.02 |

Backpressure reduced the peak queue during reconnection from 181 to 20 ready messages and mean processing lag from 6.80 to 1.02 seconds. Recovery still took approximately 18.9 seconds in both burst scenarios. The bottleneck remained the consumer: reducing waiting inside RabbitMQ moved waiting to the sensor buffer rather than making the data fresher.

Processing lag is measured from publication to completed processing/acknowledgement; data age includes the time since the original measurement. The queue limit excludes the message already being processed. No missing or repeated IDs were observed in the recorded scenarios; this is not a general exactly-once guarantee.

![Queue depth during the Assignment 3 scenarios](docs/a3/fig1_queue_depth.png)

- [Full analysis and figures](ASSIGNMENT_3.md#5-experiments-and-results)
- [Recorded raw CSV data](evidence/a3/)
- [Summary CSV](docs/a3/a3-summary.csv)
- [Queue vs. sensor buffer](docs/a3/fig3_queue_vs_sensor_buffer.png) and [data age vs. processing lag](docs/a3/fig4_age_vs_lag.png)

To regenerate figures (optional, using Python and the recorded CSV data):

```powershell
py -m pip install -r scripts\requirements.txt
py scripts\plot_assignment3.py
```

## Limitations and cleanup

This is a local, controlled experiment using one simulated sensor program, one ingestion service, one broker and one consumer. The in-memory sensor buffer and deduplication state do not survive process termination. The experiments do not establish crash durability, exactly-once delivery or production scalability. Backpressure limits the broker's ready queue but not the sensor's memory usage under indefinite overload. Each reported Assignment 3 scenario was run once, so the timings should not be treated as universal benchmarks.

Stop the applications with Ctrl+C, then stop the broker:

```powershell
docker compose stop
```

The broker must be running before starting ingestion or the consumer again. If a port is already in use, stop the conflicting local process before running the example.

## References

- Sam Newman (2021), *Building Microservices: Designing Fine-Grained Systems*, 2nd edition. O'Reilly — course theory on asynchronous messaging, reliability, resilience, observability and scaling.
- [RabbitMQ — Consumer Acknowledgements and Publisher Confirms](https://www.rabbitmq.com/docs/confirms)
- [RabbitMQ — Work Queues (.NET)](https://www.rabbitmq.com/tutorials/tutorial-two-dotnet)

The individual assignment reports contain the detailed literature references, assumptions and evaluation.
