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

Task generateTask = GenerateReadingsAsync();

while (!generateTask.IsCompleted || !pending.IsEmpty)
{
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
return 0;
