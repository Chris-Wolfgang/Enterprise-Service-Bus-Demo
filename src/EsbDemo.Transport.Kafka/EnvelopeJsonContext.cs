using System.Text.Json.Serialization;

namespace EsbDemo.Transport.Kafka;

/// <summary>The source-generated JSON metadata for <see cref="EnvelopeJson"/>.</summary>
[JsonSerializable(typeof(EnvelopeJson.Wire))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class EnvelopeJsonContext : JsonSerializerContext;
