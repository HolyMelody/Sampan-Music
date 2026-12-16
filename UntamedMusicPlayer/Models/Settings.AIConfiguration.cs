using UntamedMusicPlayer.AIConfiguration;

namespace UntamedMusicPlayer.Models;

public static partial class Settings
{
    private static bool _applyingAIConfiguration;

    private static Task SaveSoundSettingAsync<T>(string key, T value) =>
        _applyingAIConfiguration ? Task.CompletedTask : _localSettingsService.SaveSettingAsync(key, value);

    // Called synchronously on the UI thread only after the complete key set is committed.
    internal static void ApplyAIConfigurationValues(AIConfigurationSnapshot snapshot, double[]? preparedBands = null)
    {
        var bands = preparedBands ?? snapshot.BandsDb.ToArray();
        _applyingAIConfiguration = true;
        try
        {
            IsLoudnessNormalizationEnabled = snapshot.NormalizationEnabled;
            LoudnessTargetLufs = snapshot.TargetLufs;
            ReverbMixPercent = snapshot.ReverbMixPercent;
            IsEqualizerOn = snapshot.EqualizerEnabled;
            EqualizerPreampDb = snapshot.PreampDb;
            EqualizerAutoHeadroom = snapshot.AutoHeadroom;
            EqualizerBands = bands;
        }
        finally { _applyingAIConfiguration = false; }
    }
}
