namespace EsbDemo.Transport.Kafka.Tests.Integration;

/// <summary>The JSON form of an envelope; no broker needed.</summary>
public sealed class EnvelopeJsonTests
{
    [Fact]
    public void An_envelope_survives_the_round_trip_with_every_property()
    {
        var envelope = new MessageEnvelope
        {
            Sequence = 1_734_000_000_000_001,
            Topic = "order.placed",
            SourceApp = "ERP",
            CorrelationId = "corr-1",
            Fields = new Dictionary<string, string>(StringComparer.Ordinal) { ["OrderId"] = "ERP-0001", ["Total"] = "12.50" },
            Timestamp = new DateTimeOffset(2026, 12, 19, 8, 30, 0, TimeSpan.Zero),
            IsUserInitiated = true
        };

        var json = EnvelopeJson.Serialize(envelope);
        var read = EnvelopeJson.Deserialize(json)!;

        Assert.Contains("\"sourceApp\":\"ERP\"", json, StringComparison.Ordinal);
        Assert.Equal
        (
            (envelope.Sequence, envelope.Topic, envelope.SourceApp, envelope.CorrelationId, envelope.Timestamp, envelope.IsUserInitiated),
            (read.Sequence, read.Topic, read.SourceApp, read.CorrelationId, read.Timestamp, read.IsUserInitiated)
        );
        Assert.Equal(envelope.Fields, read.Fields);
    }



    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    [InlineData("""{ "topic": "t", "sourceApp": "a" }""")]
    [InlineData("""{ "topic": "t", "fields": {} }""")]
    [InlineData("""{ "sourceApp": "a", "fields": {} }""")]
    public void A_value_that_is_not_an_envelope_reads_as_null(string? json)
    {
        Assert.Null(EnvelopeJson.Deserialize(json));
    }
}
