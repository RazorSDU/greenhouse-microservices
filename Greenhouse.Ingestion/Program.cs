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
        var props = new BasicProperties
        {
            Persistent = true, ContentType = "application/json", MessageId = reading.ReadingId.ToString()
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
