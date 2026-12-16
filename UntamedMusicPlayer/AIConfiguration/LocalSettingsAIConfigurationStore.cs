using System.Text.Json;
using UntamedMusicPlayer.Contracts.Services;

namespace UntamedMusicPlayer.AIConfiguration;

/// <summary>Stores the whole sound snapshot under one existing atomically-written setting value.</summary>
public sealed class LocalSettingsAIConfigurationStore(ILocalSettingsService settings) : IAIConfigurationStore
{
    private const string StorageKey = "AIConfigurationSnapshot";
    private const int CurrentStoreVersion = 1;
    private const int MaximumStoreCharacters = 128 * 1024;
    public async Task<AIConfigurationSnapshot?> LoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = await settings.ReadRawJsonSettingAsync(StorageKey).ConfigureAwait(false);
        if (text is null) return null;
        if (text.Length > MaximumStoreCharacters)
            throw new InvalidDataException("The stored AI configuration exceeds the supported size limit.");

        AIConfigurationStoredSnapshot stored;
        try
        {
            stored = JsonSerializer.Deserialize(text, AIConfigurationJsonContext.Default.AIConfigurationStoredSnapshot)
                ?? throw new InvalidDataException("The stored AI configuration is empty.");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new InvalidDataException("The stored AI configuration is malformed; startup migration was not marked complete.", ex);
        }
        if (stored.StoreVersion != CurrentStoreVersion)
            throw new InvalidDataException($"Unsupported AI configuration store version: {stored.StoreVersion}.");
        return stored.Snapshot ?? throw new InvalidDataException("The stored AI configuration snapshot is missing.");
    }

    public async Task SaveAsync(AIConfigurationSnapshot snapshot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        cancellationToken.ThrowIfCancellationRequested();
        var text = JsonSerializer.Serialize(new AIConfigurationStoredSnapshot(CurrentStoreVersion, snapshot), AIConfigurationJsonContext.Default.AIConfigurationStoredSnapshot);
        if (text.Length > MaximumStoreCharacters)
            throw new InvalidDataException("The stored AI configuration exceeds the supported size limit.");
        // These are the actual keys read by Settings and SharedPlaybackState at startup.
        // Commit them together with metadata, rather than relying on asynchronous setters.
        var values = new Dictionary<string, string>
        {
            [StorageKey] = text,
            ["IsLoudnessNormalizationEnabled"] = snapshot.NormalizationEnabled ? "true" : "false",
            ["LoudnessTargetLufs"] = Number(snapshot.TargetLufs),
            ["ReverbMixPercent"] = Number(snapshot.ReverbMixPercent),
            ["IsEqualizerOn"] = snapshot.EqualizerEnabled ? "true" : "false",
            ["EqualizerPreampDb"] = Number(snapshot.PreampDb),
            ["EqualizerAutoHeadroom"] = snapshot.AutoHeadroom ? "true" : "false",
            ["EqualizerBands"] = "[" + string.Join(",", snapshot.BandsDb.Select(Number)) + "]",
            ["Speed"] = Number(snapshot.TempoRatio),
            ["PitchSemitones"] = Number(snapshot.PitchSemitones),
        };
        await settings.SaveRawJsonSettingsAtomicallyAsync(values).ConfigureAwait(false);
    }

    private static string Number(double value) => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

}

internal sealed record AIConfigurationStoredSnapshot(int StoreVersion, AIConfigurationSnapshot? Snapshot);
