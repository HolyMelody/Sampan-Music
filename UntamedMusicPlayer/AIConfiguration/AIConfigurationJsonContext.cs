using System.Text.Json.Serialization;

namespace UntamedMusicPlayer.AIConfiguration;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    GenerationMode = JsonSourceGenerationMode.Metadata,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    AllowDuplicateProperties = false,
    MaxDepth = 8)]
[JsonSerializable(typeof(AIConfigurationDocumentDto))]
[JsonSerializable(typeof(AIConfigurationStoredSnapshot))]
internal partial class AIConfigurationJsonContext : JsonSerializerContext;
