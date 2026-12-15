using System.Text.Json;
using Greenhouse.Shared;
using RabbitMQ.Client;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(Settings.Url);
var app = builder.Build();

// Reuse a single broker connection and channel. Serialize access to the channel.
await using var connection = await Settings.Broker().CreateConnectionAsync();
await using var channel = await connection.CreateChannelAsync(new CreateChannelOptions(
    publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true));
await Settings.DeclareQueueAsync(channel);
using var publishGate = new SemaphoreSlim(1, 1);

app.Logger.LogInformation("Queue capacity (0 = backpressure off): {Capacity}", Settings.QueueCapacity);
app.MapGet("/health", () => channel.IsOpen ? Results.Ok("ready") : Results.StatusCode(503));
app.MapPost("/readings", async (Reading reading, ILogger<Program> logger) =>
{
    if (!reading.IsValid()) return Results.BadRequest("Invalid reading.");
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    bool entered = false;
    try
    {
        await publishGate.WaitAsync(deadline.Token);
        entered = true;
        
        // Backpressure (Assignment 3): afvis nyt arbejde, når køen er fuld.
        if (Settings.QueueCapacity > 0)
        {
            var queueState = await channel.QueueDeclarePassiveAsync(Settings.Queue, deadline.Token);
            if (queueState.MessageCount >= (uint)Settings.QueueCapacity)
            {
                logger.LogInformation(
                    "THROTTLED {ReadingId}: queue depth {Depth} >= capacity {Capacity}",
                    reading.ReadingId, queueState.MessageCount, Settings.QueueCapacity);
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            }
        }

        
        var props = new BasicProperties
        {
            Persistent = true, ContentType = "application/json", MessageId = reading.ReadingId.ToString(),
            // T_published: bruges til at måle processing lag i consumeren.
            Headers = new Dictionary<string, object?> { [Settings.PublishedAtHeader] = Settings.NowMs() }
        };
        await channel.BasicPublishAsync(exchange: "", routingKey: Settings.Queue,
            mandatory: true, basicProperties: props,
            body: JsonSerializer.SerializeToUtf8Bytes(reading, Reading.Json),
            cancellationToken: deadline.Token);
        // The awaited publish confirms broker acceptance, not consumer processing.
        return Results.Accepted(value: new { status = "accepted", readingId = reading.ReadingId });
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "Publication not confirmed for {ReadingId}", reading.ReadingId);
        return Results.StatusCode(503);
    }
    finally
    {
        if (entered) publishGate.Release();
    }
});
await app.RunAsync();
