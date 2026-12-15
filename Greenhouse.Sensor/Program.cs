using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Greenhouse.Shared;

// Usage: Greenhouse.Sensor [total readings] [interval milliseconds]
if (args.Length > 2 || (args.Length > 0 && (!int.TryParse(args[0], out var n) || n < 1))
    || (args.Length > 1 && (!int.TryParse(args[1], out var ms) || ms < 0)))
{
    Console.Error.WriteLine("Usage: Greenhouse.Sensor [positive count] [nonnegative interval-ms]");
    return 2;
}
int count = args.Length > 0 ? int.Parse(args[0]) : 10;
int intervalMs = args.Length > 1 ? int.Parse(args[1]) : 1000;
using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
var pending = new ConcurrentQueue<Reading>();

// ---- Assignment 3: opvarmning, outage-simulering og målefil ----
// Opvarmning: det første HTTP-kald er langsomt (forbindelsesopsætning, JIT) og ville forurene målingerne.
try { using var warmup = await http.GetAsync($"{Settings.Url}/health"); }
catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { /* Ingestion kan være nede */ }

long startedAtMs = Settings.NowMs();
long reconnectAtMs = startedAtMs + Settings.OutageMs;   // før dette tidspunkt er "linket nede"
bool reconnected = Settings.OutageMs == 0;
bool drained = false;
long throttledTotal = 0;
long lastSampleMs = 0;

StreamWriter? sensorCsv = null;
var metricsDir = Settings.MetricsDir;
if (!string.IsNullOrWhiteSpace(metricsDir))
{
    Directory.CreateDirectory(metricsDir);
    sensorCsv = new StreamWriter(Path.Combine(metricsDir, "sensor.csv"), append: false) { AutoFlush = true };
    sensorCsv.WriteLine("timestampMs,event,pending,throttledTotal");
}

void LogEvent(string evt)
{
    lastSampleMs = Settings.NowMs();
    sensorCsv?.WriteLine(FormattableString.Invariant(
        $"{lastSampleMs},{evt},{pending.Count},{throttledTotal}"));
    if (evt != "SAMPLE")
    {
        Console.WriteLine($"EVENT {evt} pending={pending.Count} throttledTotal={throttledTotal}");
    }
}
// ---- slut Assignment 3 ----

async Task GenerateReadingsAsync() {
    for (int i = 0; i < count; i++) {
        var reading = new Reading {
            ReadingId = Guid.NewGuid(), SensorId = $"sensor-{i % 2 + 1}",
            TemperatureC = Math.Round(20 + Random.Shared.NextDouble() * 8, 1),
            RecordedAt = DateTimeOffset.UtcNow.ToString("O")
        };

        pending.Enqueue(reading);
        Console.WriteLine($"GENERATED {reading.ReadingId}");

        if (i + 1 < count) {
            await Task.Delay(intervalMs);
        }
    }
}

LogEvent("START");
Task generateTask = GenerateReadingsAsync();

while (!generateTask.IsCompleted || !pending.IsEmpty)
{
    if (Settings.NowMs() - lastSampleMs >= 250)
    {
        LogEvent("SAMPLE");
    }

    // Simuleret outage: sensoren genererer og bufferer, men kontakter ikke Ingestion.
    if (Settings.NowMs() < reconnectAtMs)
    {
        await Task.Delay(50);
        continue;
    }
    if (!reconnected)
    {
        reconnected = true;
        LogEvent("RECONNECTED");
    }
    // Første gang bufferen er tom efter en outage = replayet er færdigt.
    if (!drained && Settings.OutageMs > 0 && pending.IsEmpty)
    {
        drained = true;
        LogEvent("DRAINED");
    }

    if (!pending.TryPeek(out var reading))
    {
        await Task.Delay(100);
        continue;
    }

    try {
        using var response = await http.PostAsJsonAsync($"{Settings.Url}/readings", reading, Reading.Json);

        if (response.StatusCode == HttpStatusCode.Accepted) {
            pending.TryDequeue(out _);
            Console.WriteLine("ACCEPTED " + JsonSerializer.Serialize(reading, Reading.Json));
        }
        else if (response.StatusCode == HttpStatusCode.TooManyRequests) {
            // Backpressure fra Ingestion: aflæsningen BLIVER i bufferen. Vent og prøv igen.
            throttledTotal++;
            Console.WriteLine($"THROTTLED {reading.ReadingId}: HTTP 429, waiting {Settings.ThrottleBackoffMs} ms");
            await Task.Delay(Settings.ThrottleBackoffMs);
        }
        else {
            Console.Error.WriteLine($"NOT CONFIRMED {reading.ReadingId}: HTTP {(int)response.StatusCode}");
            await Task.Delay(2000);
        }
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) {
        Console.Error.WriteLine($"NOT CONFIRMED {reading.ReadingId}: {ex.Message}");
        await Task.Delay(2000);
    }
}

await generateTask;
// Hvis nye aflæsninger hele tiden kommer til, bliver bufferen først tom, når løkken slutter.
if (!drained && Settings.OutageMs > 0)
{
    drained = true;
    LogEvent("DRAINED");
}
LogEvent("END");
sensorCsv?.Dispose();
return 0;