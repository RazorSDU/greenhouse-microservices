using System.Text.Json;
using Greenhouse.Shared;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Globalization;
using System.Runtime.InteropServices.JavaScript;

using var stopping = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stopping.Cancel(); };
await using var connection = await Settings.Broker().CreateConnectionAsync();
await using var channel = await connection.CreateChannelAsync();
await Settings.DeclareQueueAsync(channel);
await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false);
var consumer = new AsyncEventingBasicConsumer(channel);
var processedReadingIds = new HashSet<Guid>();
var latestBySensor = new Dictionary<string, Reading>();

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

    if (!processedReadingIds.Add(reading.ReadingId)) {
        Console.WriteLine($"DUPLICATE {reading.ReadingId}; ignored.");
        await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);
        return;
    }

    var recordedAt = DateTimeOffset.Parse( reading.RecordedAt, CultureInfo.InvariantCulture );
    
    if (latestBySensor.TryGetValue(reading.SensorId, out var latest))
    {
        var latestRecordedAt = DateTimeOffset.Parse(
            latest.RecordedAt, CultureInfo.InvariantCulture);

        if (recordedAt <= latestRecordedAt)
        {
            Console.WriteLine(
                $"LATE {reading.ReadingId}; latest for {reading.SensorId} remains " +
                $"{latest.TemperatureC} C at {latest.RecordedAt}");
            Console.WriteLine("PROCESSED " + JsonSerializer.Serialize(reading, Reading.Json));
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);
            return;
        }
    }

    latestBySensor[reading.SensorId] = reading;
    Console.WriteLine($"LATEST {reading.SensorId}: {reading.TemperatureC} C at {reading.RecordedAt}");
    Console.WriteLine("PROCESSED " + JsonSerializer.Serialize(reading, Reading.Json));
    await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);
};
await channel.BasicConsumeAsync(queue: Settings.Queue, autoAck: false, consumer: consumer);
Console.WriteLine($"READY {Settings.Queue}");
try { await Task.Delay(Timeout.Infinite, stopping.Token); }
catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
