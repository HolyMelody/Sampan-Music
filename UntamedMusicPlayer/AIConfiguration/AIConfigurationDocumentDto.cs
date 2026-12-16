using System.Text.Json.Serialization;

namespace UntamedMusicPlayer.AIConfiguration;

/// <summary>Strict, versioned interchange DTO. Only this fixed shape is accepted from importers and providers.</summary>
public sealed record AIConfigurationDocumentDto
{
    [JsonRequired]
    public required string Kind { get; init; }

    [JsonRequired]
    public required int SchemaVersion { get; init; }

    [JsonRequired]
    public required string AppVersion { get; init; }

    public AIConfigurationDeviceDto? Device { get; init; }

    public AIConfigurationPreferencesDto? Preferences { get; init; }

    public AIConfigurationEffectsDto? Effects { get; init; }

    public AIConfigurationEqualizerDto? Eq { get; init; }

    public AIConfigurationOutputDto? Output { get; init; }

    public string? Explanation { get; init; }

    public IReadOnlyList<AIConfigurationEventDto>? Events { get; init; }
}

public sealed record AIConfigurationDeviceDto
{
    [JsonRequired]
    public required string Category { get; init; }
}

public sealed record AIConfigurationPreferencesDto
{
    public bool? NormalizationEnabled { get; init; }

    public double? TargetLufs { get; init; }
}

public sealed record AIConfigurationEffectsDto
{
    public double? TempoRatio { get; init; }

    public double? PitchSemitones { get; init; }

    public int? ReverbMixPercent { get; init; }
}

public sealed record AIConfigurationEqualizerDto
{
    public bool? Enabled { get; init; }

    public double? PreampDb { get; init; }

    public bool? AutoHeadroom { get; init; }

    public IReadOnlyList<double>? BandsDb { get; init; }
}

public sealed record AIConfigurationOutputDto
{
    public bool? ExclusiveMode { get; init; }
}

public sealed record AIConfigurationEventDto
{
    [JsonRequired]
    public required double AtSeconds { get; init; }

    [JsonRequired]
    public required string Operation { get; init; }

    [JsonRequired]
    public required double Value { get; init; }

    public int? BandIndex { get; init; }
}
