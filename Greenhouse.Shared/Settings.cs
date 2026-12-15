using RabbitMQ.Client;

namespace Greenhouse.Shared;

public static class Settings
{
    public static string Queue => Environment.GetEnvironmentVariable("GREENHOUSE_QUEUE")
        ?? "greenhouse.readings";
    public static string Url => Environment.GetEnvironmentVariable("GREENHOUSE_URL")
        ?? "http://127.0.0.1:8000";
    
    // ---- Assignment 3 ----
    // Navnet på headeren, hvor Ingestion lægger publiceringstidspunktet (Unix-ms).
    public const string PublishedAtHeader = "x-published-at-ms";

    // Kunstig behandlingstid i consumeren (ms). 0 = ingen forsinkelse.
    public static int ProcessingDelayMs => ReadInt("GREENHOUSE_PROCESSING_DELAY_MS", 0);
    // Maks. kødybde før Ingestion svarer 429. 0 = backpressure slået fra.
    public static int QueueCapacity => ReadInt("GREENHOUSE_QUEUE_CAPACITY", 0);
    // Simuleret outage i sensoren (ms), hvor den kun bufferer. 0 = ingen outage.
    public static int OutageMs => ReadInt("GREENHOUSE_OUTAGE_MS", 0);
    // Sensorens pause efter et 429-svar (ms).
    public static int ThrottleBackoffMs => ReadInt("GREENHOUSE_THROTTLE_BACKOFF_MS", 500);
    // Mappe til målefiler (CSV). Ikke sat = ingen filer.
    public static string? MetricsDir => Environment.GetEnvironmentVariable("GREENHOUSE_METRICS_DIR");

    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static int ReadInt(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var value) && value >= 0
            ? value
            : fallback;
    // ---- slut Assignment 3 ----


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
