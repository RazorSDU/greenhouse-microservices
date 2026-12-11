# Greenhouse Assignment 1 — Visual Studio 2026 / C#

Three executable projects, one shared code library, one RabbitMQ broker. No database or frontend. The written report is in `ASSIGNMENT_1.md`. This is the C# replacement for the Python edition; do not reuse the Python test results.

## 1. Prerequisites (Windows)

- Visual Studio 2026 (Community is fine). In Visual Studio Installer > Modify, select **ASP.NET and web development** and **.NET desktop development** (the latter is convenient for console apps). Ensure the .NET 10 SDK is installed.
- Docker Desktop running with Linux containers. Docker Compose v2.
- Windows PowerShell 5.1 or PowerShell 7. Use View > Terminal in Visual Studio and select PowerShell, or open a separate Windows PowerShell window. These are not NuGet Package Manager Console commands.
- Internet access for the initial NuGet restore and Docker image download.

Official .NET instructions: https://learn.microsoft.com/dotnet/core/install/windows
Docker Desktop: https://www.docker.com/products/docker-desktop/

Extract the ZIP to an ordinary local folder. In PowerShell, change to the extracted folder containing `Greenhouse.slnx` (replace the path with your actual path):

```powershell
Set-Location 'C:\Projects\Greenhouse_Assignment1_CSharp'
Get-ChildItem
dotnet --list-sdks
docker version
docker compose version
```

Expect a `10.0.xxx` SDK and a working Docker server. If missing, modify Visual Studio or install .NET SDK 10. Run Docker Desktop before continuing.

## 2. Open and build in Visual Studio

1. Open Visual Studio 2026 > Open a project or solution > select `Greenhouse.slnx`.
2. In Solution Explorer you should see Greenhouse.Sensor, Greenhouse.Ingestion, Greenhouse.Consumer and Greenhouse.Shared. Shared is a class library, not a fourth process.
3. Build > Build Solution (Ctrl+Shift+B). NuGet should restore RabbitMQ.Client 7.2.0 automatically.
4. Alternatively, in PowerShell in the solution root:

```powershell
dotnet restore Greenhouse.slnx
dotnet build Greenhouse.slnx
```

Expected: `Build succeeded`, zero errors. Do not treat this as observed until it actually builds on your machine.

## 3. Start the broker

From the solution root:

```powershell
docker compose up -d --wait
docker compose ps
docker compose exec rabbitmq rabbitmq-diagnostics -q ping
```

The compose file starts RabbitMQ 4.1 with the management UI. Open http://localhost:15672 in your browser. Login: `greenhouse` / `greenhouse-local`. Both ports bind only to localhost. These are demonstration credentials, not production credentials. Leave Docker running.

## 4. Start the three applications

Use three separate PowerShell terminals, each in the extracted solution folder. In Visual Studio, you can open terminal tabs or use standalone PowerShell windows. Use these commands (no launch profiles are necessary):

**Terminal 1 — Ingestion:**

```powershell
dotnet run --project .\Greenhouse.Ingestion --no-build
```

Wait for `Now listening on: http://127.0.0.1:8000`. In another terminal, confirm HTTP health:

```powershell
Invoke-RestMethod http://127.0.0.1:8000/health
```

Expected: `ready`.

**Terminal 2 — Live consumer:**

```powershell
dotnet run --project .\Greenhouse.Consumer --no-build
```

Expected: `READY greenhouse.readings`. In RabbitMQ UI select Queues and Streams > greenhouse.readings. One consumer, zero ready messages on a fresh queue.

**Terminal 3 — Sensors:**

```powershell
dotnet run --project .\Greenhouse.Sensor --no-build -- 3 1000
```

Arguments are **total reading count**, **milliseconds between readings**. Two simulated sensor IDs alternate. Default: 10 readings, 1000 ms interval. Sensor prints `ACCEPTED {json}`; consumer prints `PROCESSED {json}`. The actual GUIDs, temperatures and timestamps vary. Three accepted readings should yield three processed readings with matching payloads. The sensor exits when done.

If you prefer the Visual Studio debugger, right-click Greenhouse.Ingestion > Set as Startup Project and start it (F5 or Ctrl+F5), after starting RabbitMQ. Then start the consumer and sensor from PowerShell as above. Do not start a second ingestion instance on the same port. PowerShell is recommended for the controlled start/stop experiments.

## 5. Manual acceptance demonstration

Make sure the manual queue starts empty (check the management UI; do not purge a queue with data you need). Do not leave an extra consumer running. If necessary use a fresh queue by setting `$env:GREENHOUSE_QUEUE = 'greenhouse.manual.demo'` in all three terminals **before** starting apps.

A1: Normal delivery: send three readings as in step 4. Compare IDs and four fields, then run:

```powershell
docker compose exec rabbitmq rabbitmqctl list_queues name messages_ready messages_unacknowledged consumers
```

Expected row for your queue: 0 ready, 0 unacknowledged, 1 consumer.

A2: Stop only the consumer (Ctrl+C in terminal 2), leave ingestion and RabbitMQ running. In terminal 3:

```powershell
dotnet run --project .\Greenhouse.Sensor --no-build -- 5 500
docker compose exec rabbitmq rabbitmqctl list_queues name messages_ready messages_unacknowledged consumers
```

Expected: five accepted readings, queue 5 ready / 0 unacknowledged / 0 consumers. This is consumer downtime, NOT sensor network outage (Assignment 2).

A3: Restart consumer in terminal 2:

```powershell
dotnet run --project .\Greenhouse.Consumer --no-build
```

Expect five processed events; queue returns to 0 ready / 0 unacknowledged / 1 consumer. A4: compare all eight accepted events across the two phases against all eight consumer outputs. No missing or repeated IDs in this controlled test. This is not a general exactly-once guarantee.

Take screenshots of queue counts before and after restart if desired. Automated evidence below is stronger than screenshots alone.

## 6. Automated acceptance (recommended)

Leave RabbitMQ running. Stop the manual applications with Ctrl+C. In a new PowerShell window at solution root run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Test-Assignment1.ps1
```

The execution policy option applies only to this new process; it does not change your machine's policy. Review the script before running it. If group policy blocks execution, use your institution's approved process rather than bypassing it.

The script builds the solution, starts the actual apps with a uniquely named queue and port 18000, runs A1–A4, rejects six invalid HTTP payloads (A5), checks that none reached the queue, writes evidence, and stops only the processes it started. It deletes only its own test queue on success. A failed queue is retained for diagnosis. Normal applications on port 8000 and their queue are untouched. It waits for management statistics to update, so the script may take several polling intervals.

Expected output (not a measured result):

```text
PASS A1: normal delivery (3 accepted, 3 processed)
PASS A2: 5 accepted while consumer offline; 5 queued
PASS A3/A4: 5 processed after restart; all 8 IDs and payloads match
PASS A5: six invalid requests rejected; queue unchanged
Evidence: ...\evidence\run-...
```

After the command, `$LASTEXITCODE` must equal 0. Read the actual report:

```powershell
$latest = Get-ChildItem .\evidence -Directory -Filter 'run-*' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
Get-Content (Join-Path $latest.FullName 'result.json')
```

`status` must be `PASS`; Build and A1–A5 must pass. Inspect the `.out.log` and `.err.log` files as necessary. If it fails, do not claim success. Use `error`, `build.log` and process logs to diagnose, fix and rerun. The test only covers this workload and failure model.

| Criterion | Required evidence |
|---|---|
| Build | Zero errors from .NET build |
| A1 | Three accepted and processed, matching readings, queue empty |
| A2 | Five accepted, five ready, zero consumers |
| A3 | Five processed after restart, queue empty |
| A4 | Eight unique matching IDs and payloads across both phases |
| A5 | Six invalid HTTP requests return 400, queue remains empty |

A5 replaces the earlier Python-specific mock tests with real HTTP contract tests. Publication confirmation and consumer acknowledgement are implemented and covered by the normal queue behaviour; the 503 failure path is not a separate automated scenario in this first assignment.

## 7. Report and submit

Open `ASSIGNMENT_1.md` in Visual Studio or a Markdown editor. Fill the actual-results table using the newest `result.json`, record the versions and evidence path, and update the conditional discussion/conclusion if supported by the results. Include the solution source, report and evidence folder in submission. The teacher decides formal academic acceptance. Nothing in this package claims that execution already succeeded on Windows.

## 8. Troubleshooting / cleanup

- `dotnet` missing or NETSDK1045: install the .NET 10 SDK and reopen terminal / Visual Studio.
- Docker server unavailable: start Docker Desktop and choose Linux containers.
- Port 5672 or 15672 unavailable: stop conflicting local RabbitMQ instance or other container; don't start two brokers on the same ports.
- Port 8000 occupied: stop the other ingestion instance. Port 18000 is reserved by the acceptance script while running.
- Authentication error: verify compose credentials and ensure another broker is not listening locally. The compose default credentials only initialize a new broker; old containers may have different credentials.
- Broker startup errors: `docker compose logs rabbitmq`.
- Ingestion cannot connect: start RabbitMQ first, check health, then restart ingestion. Automatic broker reconnection is deliberately outside this exercise.
- No messages: inspect consumer output, queue name and health; ensure all programs use the same GREENHOUSE_QUEUE and GREENHOUSE_URL defaults or overrides.
- If a queue already exists with different declaration settings, use a fresh queue name in all terminals instead of deleting existing data.
- Shutdown: stop each application with Ctrl+C, then `docker compose stop` to preserve the container. `docker compose down` removes the container; this demo has no explicitly managed named data volume, so do not depend on preservation across recreation.

## Design references

Sam Newman, *Building Microservices*, 2nd edition (2021), Chapters 1, 2, 4, 5 and 9 (printed page references in report). RabbitMQ .NET examples: https://www.rabbitmq.com/tutorials/tutorial-two-dotnet and https://www.rabbitmq.com/tutorials/tutorial-seven-dotnet. Package: https://www.nuget.org/packages/RabbitMQ.Client/7.2.0.
