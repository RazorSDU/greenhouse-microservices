using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Greenhouse.Shared;

// The wire contract, not a shared database or shared mutable state.
public sealed record Reading
{
    public required Guid ReadingId { get; init; }
    public required string SensorId { get; init; }
    public required double TemperatureC { get; init; }
    public required string RecordedAt { get; init; }

    public bool IsValid() => ReadingId != Guid.Empty
        && !string.IsNullOrWhiteSpace(SensorId)
        && double.IsFinite(TemperatureC)
        && RecordedAt is not null
        && Regex.IsMatch(RecordedAt, @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})$")
        && DateTimeOffset.TryParse(RecordedAt, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _);

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}
