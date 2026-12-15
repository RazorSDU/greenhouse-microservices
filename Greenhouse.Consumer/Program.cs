using System.Globalization;
using System.Text.Json;
using Greenhouse.Shared;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

using var stopping = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stopping.Cancel(); };
await using var connection = await Settings.Broker().CreateConnectionAsync();
await using var channel = await connection.CreateChannelAsync();
await Settings.DeclareQueueAsync(channel);
await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false);
var consumer = new AsyncEventingBasicConsumer(channel);
var processedReadingIds = new HashSet<Guid>();
var latestBySensor = new Dictionary<string, Reading>();

// ---- Assignment 3: målefiler (kun hvis GREENHOUSE_METRICS_DIR er sat) ----
StreamWriter? messagesCsv = null;
StreamWriter? depthCsv = null;
var metricsDir = Settings.MetricsDir;
if (!string.IsNullOrWhiteSpace(metricsDir))
{
    Directory.CreateDirectory(metricsDir);
    messagesCsv = new StreamWriter(Path.Combine(metricsDir, "messages.csv"), append: false) { AutoFlush = true };
    messagesCsv.WriteLine("readingId,sensorId,recordedAtMs,publishedAtMs,completedAtMs,processingLagMs,ageMs,outcome");
    depthCsv = new StreamWriter(Path.Combine(metricsDir, "depth.csv"), append: false) { AutoFlush = true };
    depthCsv.WriteLine("timestampMs,queueDepth");
}

// Måler kødybden hvert 250. ms på en separat kanal, uafhængigt af consumerens egen kanal.
async Task SampleQueueDepthAsync(CancellationToken token)
{
    await using var probe = await connection.CreateChannelAsync(cancellationToken: token);
    while (!token.IsCancellationRequested)
    {
        var state = await probe.QueueDeclarePassiveAsync(Settings.Queue, token);
        depthCsv?.WriteLine(FormattableString.Invariant($"{Settings.NowMs()},{state.MessageCount}"));
        await Task.Delay(250, token);
    }
}
// ---- slut Assignment 3 (målefiler) ----

consumer.ReceivedAsync += async (_, delivery) =>
{
    Reading? reading;
    try { reading = JsonSerializer.Deserialize<Reading>(delivery.Body.Span, Reading.Json); }
    catch (JsonException) { reading = null; }
    if (reading is null || !reading.IsValid())
    {
        Console.Error.WriteLine("Invalid reading; rejected without requeue.");
        await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false);
        return;
    }

    // T_published fra headeren, som Ingestion satte. null hvis headeren mangler.
    long? publishedAtMs = null;
    var headers = delivery.BasicProperties.Headers;
    if (headers is not null
        && headers.TryGetValue(Settings.PublishedAtHeader, out var rawPublishedAt)
        && rawPublishedAt is not null)
    {
        publishedAtMs = Convert.ToInt64(rawPublishedAt, CultureInfo.InvariantCulture);
    }

    var recordedAt = DateTimeOffset.Parse(reading.RecordedAt, CultureInfo.InvariantCulture);

    // Assignment 3: kunstig behandlingstid. Alle leverede beskeder koster tid, også dubletter.
    if (Settings.ProcessingDelayMs > 0)
    {
        await Task.Delay(Settings.ProcessingDelayMs);
    }

    string outcome;
    if (!processedReadingIds.Add(reading.ReadingId))
    {
        outcome = "DUPLICATE";
        Console.WriteLine($"DUPLICATE {reading.ReadingId}; ignored.");
    }
    else
    {
        if (latestBySensor.TryGetValue(reading.SensorId, out var latest)
            && recordedAt <= DateTimeOffset.Parse(latest.RecordedAt, CultureInfo.InvariantCulture))
        {
            outcome = "LATE";
            Console.WriteLine(
                $"LATE {reading.ReadingId}; latest for {reading.SensorId} remains " +
                $"{latest.TemperatureC} C at {latest.RecordedAt}");
        }
        else
        {
            latestBySensor[reading.SensorId] = reading;
            outcome = "LATEST";
            Console.WriteLine($"LATEST {reading.SensorId}: {reading.TemperatureC} C at {reading.RecordedAt}");
        }
        Console.WriteLine("PROCESSED " + JsonSerializer.Serialize(reading, Reading.Json));
    }

    await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);

    // T_completed = behandlet og ack'et.
    var completedAtMs = Settings.NowMs();
    long recordedAtMs = recordedAt.ToUnixTimeMilliseconds();
    long? processingLagMs = completedAtMs - publishedAtMs;   // publicering -> færdig
    long ageMs = completedAtMs - recordedAtMs;               // måling -> færdig
    messagesCsv?.WriteLine(FormattableString.Invariant(
        $"{reading.ReadingId},{reading.SensorId},{recordedAtMs},{publishedAtMs},{completedAtMs},{processingLagMs},{ageMs},{outcome}"));
};

// Sampleren startes før BasicConsume, så en eventuel startbacklog også bliver målt.
var sampler = depthCsv is null ? Task.CompletedTask : SampleQueueDepthAsync(stopping.Token);
await channel.BasicConsumeAsync(queue: Settings.Queue, autoAck: false, consumer: consumer);
Console.WriteLine($"READY {Settings.Queue}");
Console.WriteLine($"CONFIG processingDelayMs={Settings.ProcessingDelayMs} metricsDir={metricsDir ?? "(off)"}");
try { await Task.Delay(Timeout.Infinite, stopping.Token); }
catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
try { await sampler; }
catch (OperationCanceledException) { }
messagesCsv?.Dispose();
depthCsv?.Dispose();