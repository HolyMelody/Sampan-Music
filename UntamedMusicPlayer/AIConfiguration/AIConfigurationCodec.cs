using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UntamedMusicPlayer.AIConfiguration;

public interface IAIConfigurationCodec
{
    AIConfigurationPreview PreviewImport(string json, AIConfigurationSnapshot current, long revision);
    string Export(string kind, string appVersion, AIConfigurationSnapshot snapshot);
}

/// <summary>Strictly parses the fixed v1 interchange shape; it never executes imported content.</summary>
public sealed class AIConfigurationCodec : IAIConfigurationCodec
{
    public const int CurrentSchemaVersion = 1;
    public const int MaximumDocumentBytes = 64 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    public AIConfigurationPreview PreviewImport(string json, AIConfigurationSnapshot current, long revision)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(current);
        try
        {
            if (StrictUtf8.GetByteCount(json) > MaximumDocumentBytes)
                throw new AIConfigurationValidationException("The configuration exceeds 64 KiB.");
        }
        catch (EncoderFallbackException)
        {
            throw new AIConfigurationValidationException("The configuration contains invalid Unicode.");
        }

        AIConfigurationDocumentDto document;
        try
        {
            document = JsonSerializer.Deserialize(json, AIConfigurationJsonContext.Default.AIConfigurationDocumentDto)
                ?? throw new AIConfigurationValidationException("The JSON root must be an object.");
        }
        catch (AIConfigurationValidationException) { throw; }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        {
            throw new AIConfigurationValidationException("The configuration JSON is malformed or contains an unsupported field.");
        }

        Validate(document);
        var candidate = Merge(document, current);
        if (document.Output?.ExclusiveMode is { } exclusiveMode && exclusiveMode != current.ExclusiveMode)
            throw new AIConfigurationValidationException("output.exclusiveMode cannot change the current device routing mode.");
        var changes = DescribeChanges(current, candidate);
        if (changes.Count == 0 && document.Events is null && document.Device is null && document.Explanation is null)
            throw new AIConfigurationValidationException("The configuration contains no changes.");
        var hasExecutableEvents = document.Kind == "djPlan" && document.Events is { Count: > 0 };
        var warnings = hasExecutableEvents
            ? new[] { "DJ playback cues are not enabled yet because source-position and seek behavior are not verified." }
            : Array.Empty<string>();
        return new AIConfigurationPreview(
            Guid.NewGuid(), document.Kind, revision, Clone(current), Clone(candidate), Array.AsReadOnly(changes.ToArray()), Array.AsReadOnly(warnings))
        { CanApply = !hasExecutableEvents };
    }

    public string Export(string kind, string appVersion, AIConfigurationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (kind is not ("soundProfile" or "djPlan"))
            throw new ArgumentOutOfRangeException(nameof(kind));
        var document = new AIConfigurationDocumentDto
        {
            Kind = kind,
            SchemaVersion = CurrentSchemaVersion,
            AppVersion = ValidateAppVersion(appVersion),
            Preferences = new() { NormalizationEnabled = snapshot.NormalizationEnabled, TargetLufs = snapshot.TargetLufs },
            Effects = new() { TempoRatio = snapshot.TempoRatio, PitchSemitones = snapshot.PitchSemitones, ReverbMixPercent = snapshot.ReverbMixPercent },
            Eq = new() { Enabled = snapshot.EqualizerEnabled, PreampDb = snapshot.PreampDb, AutoHeadroom = snapshot.AutoHeadroom, BandsDb = snapshot.BandsDb.ToArray() },
        };
        // Omit optional device context and explanation by default to minimize exported data.
        if (kind == "djPlan")
            document = new AIConfigurationDocumentDto
            {
                Kind = document.Kind, SchemaVersion = document.SchemaVersion, AppVersion = document.AppVersion,
                Preferences = document.Preferences, Effects = document.Effects, Eq = document.Eq,
                Events = snapshot.Events?.ToArray() ?? throw new ArgumentException("A DJ plan needs events.", nameof(snapshot)),
            };
        return JsonSerializer.Serialize(document, AIConfigurationJsonContext.Default.AIConfigurationDocumentDto);
    }

    private static void Validate(AIConfigurationDocumentDto document)
    {
        if (document.Kind is not ("soundProfile" or "djPlan"))
            throw new AIConfigurationValidationException("Unknown configuration kind.");
        if (document.SchemaVersion != CurrentSchemaVersion)
            throw new AIConfigurationValidationException("Unsupported schemaVersion.");
        ValidateAppVersion(document.AppVersion);
        if (document.Explanation is { } explanation && (explanation.EnumerateRunes().Count() > 500 || explanation.Any(char.IsControl)))
            throw new AIConfigurationValidationException("explanation must contain at most 500 printable characters.");
        if (document.Device is { Category: not ("headphones" or "speakers" or "car" or "other") })
            throw new AIConfigurationValidationException("Unknown device category.");
        if (document.Preferences is { NormalizationEnabled: null, TargetLufs: null })
            throw new AIConfigurationValidationException("preferences must contain a supported value.");
        if (document.Preferences?.TargetLufs is { } target && !InRange(target, -30, -5))
            throw new AIConfigurationValidationException("targetLufs must be between -30 and -5.");
        if (document.Effects is { TempoRatio: null, PitchSemitones: null, ReverbMixPercent: null })
            throw new AIConfigurationValidationException("effects must contain a supported value.");
        if (document.Effects?.TempoRatio is { } tempo && !InRange(tempo, 0.25, 2))
            throw new AIConfigurationValidationException("tempoRatio must be between 0.25 and 2.");
        if (document.Effects?.PitchSemitones is { } pitch && !InRange(pitch, -6, 6))
            throw new AIConfigurationValidationException("pitchSemitones must be between -6 and 6.");
        if (document.Effects?.ReverbMixPercent is { } reverb && reverb is < 0 or > 60)
            throw new AIConfigurationValidationException("reverbMixPercent must be between 0 and 60.");
        if (document.Eq is { Enabled: null, PreampDb: null, AutoHeadroom: null, BandsDb: null })
            throw new AIConfigurationValidationException("eq must contain a supported value.");
        if (document.Eq?.PreampDb is { } preamp && !InRange(preamp, -24, 0))
            throw new AIConfigurationValidationException("preampDb must be between -24 and 0.");
        if (document.Eq?.BandsDb is { } bands && (bands.Count != 10 || bands.Any(gain => !InRange(gain, -12, 12))))
            throw new AIConfigurationValidationException("bandsDb must contain exactly 10 values between -12 and 12.");
        if (document.Output is { ExclusiveMode: null })
            throw new AIConfigurationValidationException("output must contain exclusiveMode.");

        if (document.Kind == "soundProfile" && document.Events is not null)
            throw new AIConfigurationValidationException("events are allowed only in djPlan.");
        if (document.Kind == "djPlan") ValidateEvents(document.Events);
        if (document.Preferences is null && document.Effects is null && document.Eq is null && document.Output is null
            && document.Device is null && document.Explanation is null && document.Events is null)
            throw new AIConfigurationValidationException("The configuration has no supported fields.");
    }

    private static void ValidateEvents(IReadOnlyList<AIConfigurationEventDto>? events)
    {
        if (events is null || events.Count is < 1 or > 64)
            throw new AIConfigurationValidationException("djPlan requires between 1 and 64 events.");
        var previous = -1d;
        foreach (var item in events)
        {
            if (item is null) throw new AIConfigurationValidationException("DJ events cannot be null.");
            if (!double.IsFinite(item.AtSeconds) || item.AtSeconds < 0 || item.AtSeconds > 14_400 || item.AtSeconds - previous < 0.25)
                throw new AIConfigurationValidationException("DJ event times must increase by at least 0.25 seconds within four hours.");
            previous = item.AtSeconds;
            var valid = item.Operation switch
            {
                "setTempoRatio" => item.BandIndex is null && InRange(item.Value, 0.25, 2),
                "setPitchSemitones" => item.BandIndex is null && InRange(item.Value, -6, 6),
                "setReverbMixPercent" => item.BandIndex is null && InRange(item.Value, 0, 60) && item.Value == Math.Truncate(item.Value),
                "setEqBandDb" => item.BandIndex is >= 0 and < 10 && InRange(item.Value, -12, 12),
                _ => false,
            };
            if (!valid) throw new AIConfigurationValidationException("DJ event operation or its parameters are invalid.");
        }
    }

    private static string ValidateAppVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version) || version.Length > 32
            || !System.Text.RegularExpressions.Regex.IsMatch(version, @"^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw new AIConfigurationValidationException("appVersion must be a SemVer-style version of at most 32 characters.");
        return version;
    }

    private static bool InRange(double value, double minimum, double maximum) => double.IsFinite(value) && value >= minimum && value <= maximum;

    private static AIConfigurationSnapshot Clone(AIConfigurationSnapshot value) => value with
    {
        BandsDb = Array.AsReadOnly(value.BandsDb.ToArray()),
        Events = value.Events is null ? null : Array.AsReadOnly(value.Events.Select(item => item with { }).ToArray()),
    };

    private static AIConfigurationSnapshot Merge(AIConfigurationDocumentDto document, AIConfigurationSnapshot current) => current with
    {
        DeviceCategory = document.Device?.Category ?? current.DeviceCategory,
        NormalizationEnabled = document.Preferences?.NormalizationEnabled ?? current.NormalizationEnabled,
        TargetLufs = document.Preferences?.TargetLufs ?? current.TargetLufs,
        TempoRatio = document.Effects?.TempoRatio ?? current.TempoRatio,
        PitchSemitones = document.Effects?.PitchSemitones ?? current.PitchSemitones,
        ReverbMixPercent = document.Effects?.ReverbMixPercent ?? current.ReverbMixPercent,
        EqualizerEnabled = document.Eq?.Enabled ?? current.EqualizerEnabled,
        PreampDb = document.Eq?.PreampDb ?? current.PreampDb,
        AutoHeadroom = document.Eq?.AutoHeadroom ?? current.AutoHeadroom,
        BandsDb = document.Eq?.BandsDb?.ToArray() ?? current.BandsDb.ToArray(),
        ExclusiveMode = document.Output?.ExclusiveMode ?? current.ExclusiveMode,
        Explanation = document.Explanation ?? current.Explanation,
        Events = document.Events?.ToArray() ?? current.Events,
    };

    private static IReadOnlyList<AIConfigurationChange> DescribeChanges(AIConfigurationSnapshot before, AIConfigurationSnapshot after)
    {
        var changes = new List<AIConfigurationChange>();
        Add(nameof(after.DeviceCategory), before.DeviceCategory, after.DeviceCategory);
        Add(nameof(after.NormalizationEnabled), before.NormalizationEnabled, after.NormalizationEnabled);
        Add(nameof(after.TargetLufs), before.TargetLufs, after.TargetLufs);
        Add(nameof(after.TempoRatio), before.TempoRatio, after.TempoRatio);
        Add(nameof(after.PitchSemitones), before.PitchSemitones, after.PitchSemitones);
        Add(nameof(after.ReverbMixPercent), before.ReverbMixPercent, after.ReverbMixPercent);
        Add(nameof(after.EqualizerEnabled), before.EqualizerEnabled, after.EqualizerEnabled);
        Add(nameof(after.PreampDb), before.PreampDb, after.PreampDb);
        Add(nameof(after.AutoHeadroom), before.AutoHeadroom, after.AutoHeadroom);
        if (!before.BandsDb.SequenceEqual(after.BandsDb))
            changes.Add(new(nameof(after.BandsDb), string.Join(", ", before.BandsDb), string.Join(", ", after.BandsDb)));
        Add(nameof(after.ExclusiveMode), before.ExclusiveMode, after.ExclusiveMode);
        if (!EventsEqual(before.Events, after.Events))
            changes.Add(new(nameof(after.Events), before.Events is null ? "none" : $"{before.Events.Count} events", after.Events is null ? "none" : $"{after.Events.Count} events"));
        Add(nameof(after.Explanation), before.Explanation, after.Explanation);
        return changes;

        void Add<T>(string name, T oldValue, T newValue)
        {
            if (!EqualityComparer<T>.Default.Equals(oldValue, newValue))
                changes.Add(new(name, Convert.ToString(oldValue, CultureInfo.InvariantCulture) ?? "", Convert.ToString(newValue, CultureInfo.InvariantCulture) ?? ""));
        }
    }

    private static bool EventsEqual(IReadOnlyList<AIConfigurationEventDto>? left, IReadOnlyList<AIConfigurationEventDto>? right) =>
        left is null ? right is null : right is not null && left.SequenceEqual(right);
}
