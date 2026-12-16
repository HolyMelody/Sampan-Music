namespace UntamedMusicPlayer.Models;

public static partial class Settings
{
    public static int ReverbMixPercent
    {
        get;
        set
        {
            var safe = Math.Clamp(value, 0, 60);
            if (field == safe) return;
            field = safe;
            SaveSoundSettingAsync(nameof(ReverbMixPercent), safe);
        }
    }

    /// <summary>EQ 前级衰减；与用户的播放音量独立。</summary>
    public static double EqualizerPreampDb
    {
        get;
        set
        {
            var safe = double.IsFinite(value) ? Math.Clamp(value, -24, 0) : 0;
            if (field == safe) return;
            field = safe;
            SaveSoundSettingAsync(nameof(EqualizerPreampDb), safe);
        }
    }

    /// <summary>为提升的频段保留额外余量；默认开启，不是峰值限制器。</summary>
    public static bool EqualizerAutoHeadroom
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            SaveSoundSettingAsync(nameof(EqualizerAutoHeadroom), value);
            Data.MusicPlayer?.RefreshEqualizer();
        }
    } = true;

    public static double GetEqualizerEffectivePreampDb(double[] bands, double preampDb, bool automatic)
    {
        var manual = double.IsFinite(preampDb) ? Math.Clamp(preampDb, -24, 0) : 0;
        if (!automatic) return manual;
        // Cascaded filters can overlap: sum the positive band gains rather than
        // subtracting only the tallest slider. This is deliberately conservative.
        var reserve = bands.Where(double.IsFinite).Sum(gain => Math.Max(0, Math.Clamp(gain, -12, 12)));
        return Math.Min(manual, -reserve);
    }

    /// <summary>
    /// 把声音相关的键按当前内存态全部写盘并等写完。
    /// 关掉声音工作室时调用：setter 里的保存是 fire-and-forget，
    /// 拖完立刻关程序会来不及落盘，表现为“改了不保存”。
    /// </summary>
    internal static async Task PersistSoundSettingsAsync()
    {
        try
        {
            await SaveSoundSettingAsync(nameof(IsEqualizerOn), IsEqualizerOn);
            await SaveSoundSettingAsync(nameof(EqualizerBands), EqualizerBands);
            await SaveSoundSettingAsync(nameof(EqualizerPreset), EqualizerPreset);
            await SaveSoundSettingAsync(nameof(EqualizerUserPresets), EqualizerUserPresets);
            await SaveSoundSettingAsync(nameof(EqualizerPreampDb), EqualizerPreampDb);
            await SaveSoundSettingAsync(nameof(EqualizerAutoHeadroom), EqualizerAutoHeadroom);
            await SaveSoundSettingAsync(nameof(ReverbMixPercent), ReverbMixPercent);
        }
        catch { }
    }
}
