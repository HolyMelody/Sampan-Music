namespace UntamedMusicPlayer.AIConfiguration;

public sealed record AIConfigurationSnapshot
{
    public string? DeviceCategory { get; init; }
    public bool NormalizationEnabled { get; init; }
    public double TargetLufs { get; init; } = -18;
    public double TempoRatio { get; init; } = 1;
    public double PitchSemitones { get; init; }
    public int ReverbMixPercent { get; init; }
    public bool EqualizerEnabled { get; init; }
    public double PreampDb { get; init; }
    public bool AutoHeadroom { get; init; } = true;
    public IReadOnlyList<double> BandsDb { get; init; } = new double[10];
    public bool ExclusiveMode { get; init; }
    public string? Explanation { get; init; }
    public IReadOnlyList<AIConfigurationEventDto>? Events { get; init; }
}

public sealed record AIConfigurationChange(string Field, string Before, string After);

public sealed record AIConfigurationPreview(
    Guid Id,
    string Kind,
    long BaseRevision,
    AIConfigurationSnapshot Current,
    AIConfigurationSnapshot Candidate,
    IReadOnlyList<AIConfigurationChange> Changes,
    IReadOnlyList<string> Warnings)
{
    public bool CanApply { get; init; } = true;
}

public sealed class AIConfigurationValidationException(string message) : Exception(message);
