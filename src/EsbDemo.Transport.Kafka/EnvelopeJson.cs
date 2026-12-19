using System.Text.Json;
using System.Text.Json.Serialization;

namespace EsbDemo.Transport.Kafka;

/// <summary>
/// Writes an envelope as the JSON value of a Kafka message, and reads it back.
/// </summary>
internal static class EnvelopeJson
{
    public static string Serialize(MessageEnvelope envelope) =>
        JsonSerializer.Serialize
        (
            new Wire
            {
                Sequence = envelope.Sequence,
                Topic = envelope.Topic,
                SourceApp = envelope.SourceApp,
                CorrelationId = envelope.CorrelationId,
                Fields = new Dictionary<string, string>(envelope.Fields, StringComparer.Ordinal),
                Timestamp = envelope.Timestamp,
                IsUserInitiated = envelope.IsUserInitiated
            },
            EnvelopeJsonContext.Default.Wire
        );



    /// <summary>Reads an envelope; <see langword="null"/> for a value that is not one.</summary>
    public static MessageEnvelope? Deserialize(string? json)
    {
        if (string.IsNullOrEmpty(json))
            return null;

        Wire? wire;
        try
        {
            wire = JsonSerializer.Deserialize(json, EnvelopeJsonContext.Default.Wire);
        }
        catch (JsonException)
        {
            return null;
        }

        if (wire?.Topic is null || wire.SourceApp is null || wire.Fields is null)
            return null;

        return new MessageEnvelope
        {
            Sequence = wire.Sequence,
            Topic = wire.Topic,
            SourceApp = wire.SourceApp,
            CorrelationId = wire.CorrelationId,
            Fields = wire.Fields,
            Timestamp = wire.Timestamp,
            IsUserInitiated = wire.IsUserInitiated
        };
    }



    internal sealed class Wire
    {
        public long Sequence { get; set; }



        public string? Topic { get; set; }



        public string? SourceApp { get; set; }



        public string? CorrelationId { get; set; }



        public Dictionary<string, string>? Fields { get; set; }



        public DateTimeOffset Timestamp { get; set; }



        public bool IsUserInitiated { get; set; }
    }
}
