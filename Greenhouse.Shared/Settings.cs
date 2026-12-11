using RabbitMQ.Client;

namespace Greenhouse.Shared;

public static class Settings
{
    public static string Queue => Environment.GetEnvironmentVariable("GREENHOUSE_QUEUE")
        ?? "greenhouse.readings";
    public static string Url => Environment.GetEnvironmentVariable("GREENHOUSE_URL")
        ?? "http://127.0.0.1:8000";

    public static ConnectionFactory Broker() => new()
    {
        HostName = "127.0.0.1", Port = 5672,
        UserName = "greenhouse", Password = "greenhouse-local",
        // Recovery of broker connections is outside this assignment's failure model.
        AutomaticRecoveryEnabled = false,
        RequestedConnectionTimeout = TimeSpan.FromSeconds(5)
    };

    public static async Task DeclareQueueAsync(IChannel channel) =>
        await channel.QueueDeclareAsync(queue: Queue, durable: true,
            exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "classic" });
}
