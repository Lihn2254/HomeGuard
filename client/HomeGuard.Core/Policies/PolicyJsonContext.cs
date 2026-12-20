using System.Text.Json.Serialization;

namespace HomeGuard.Core.Policies;

/// <summary>Source-generated System.Text.Json metadata for the policy model.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowDuplicateProperties = false,
    WriteIndented = true,
    IndentSize = 2)]
[JsonSerializable(typeof(Policy))]
internal sealed partial class PolicyJsonContext : JsonSerializerContext;
