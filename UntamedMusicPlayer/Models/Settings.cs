using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using UntamedMusicPlayer.Contracts.Services;
using UntamedMusicPlayer.Helpers;
using Windows.UI;
using Windows.UI.Text;

namespace UntamedMusicPlayer.Models;

public static partial class Settings
{
    private static readonly ILocalSettingsService _localSettingsService =
        App.GetService<ILocalSettingsService>();

    #region 设置属性
    /// <summary>
    /// 是否是第一次使用本软件
    /// </summary>
    public static bool NotFirstUsed
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(NotFirstUsed), true);
            }
        }
    }

    /// <summary>是否启用 EBU R128 响度归一，默认关闭。</summary>
    public static bool IsLoudnessNormalizationEnabled
    {
        get;
        set
        {
            if (field != value) { field = value; _localSettingsService.SaveSettingAsync(nameof(IsLoudnessNormalizationEnabled), value); Data.MusicPlayer?.RefreshNormalization(); }
        }
    }

    /// <summary>响度目标（LUFS），默认 -18。</summary>
    public static double LoudnessTargetLufs
    {
        get;
        set
        {
            value = Math.Clamp(value, -30, -5);
            if (field != value) { field = value; _localSettingsService.SaveSettingAsync(nameof(LoudnessTargetLufs), value); Data.MusicPlayer?.RefreshNormalization(); }
        }
    } = -18;

    /// <summary>同专辑无缝边界间隔（秒），默认 0。</summary>
    public static double AlbumBoundaryGapSeconds
    {
        get;
        set
        {
            value = Math.Clamp(value, 0, 2);
            if (field != value) { field = value; _localSettingsService.SaveSettingAsync(nameof(AlbumBoundaryGapSeconds), value); }
        }
    }
    /// <summary>是否为独占模式。</summary>
    public static bool IsExclusiveMode
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(IsExclusiveMode), value);
            }
        }
    }

    /// <summary>
    /// 仅添加歌曲所在文件夹
    /// </summary>
    public static bool IsOnlyAddSpecificFolder
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(IsOnlyAddSpecificFolder), value);
            }
        }
    }

    /// <summary>
    /// 歌词字体
    /// </summary>
    public static FontFamily FontFamily
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(FontFamily), value.Source);
            }
        }
    } = null!;

    /// <summary>
    /// 歌词字号
    /// </summary>
    public static double LyricPageCurrentFontSize
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(LyricPageCurrentFontSize), value);
            }
        }
    }

    public static double LyricPageNotCurrentFontSize
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(LyricPageNotCurrentFontSize), value);
            }
        }
    }

    /// <summary>
    /// 歌词字重
    /// </summary>
    public static FontWeight LyricPageFontWeight
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(LyricPageFontWeight), value.Weight);
            }
        }
    }

    /// <summary>
    /// 全局歌词时间偏移
    /// </summary>
    public static int GlobalLyricOffset
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(GlobalLyricOffset), value);
            }
        }
    }

    /// <summary>
    /// 灵动岛位置：记住上次拖到的地方
    /// </summary>
    public static double IslandX
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                // NaN 不是合法 JSON 数字，只在拿到真实坐标时才落盘
                if (!double.IsNaN(value))
                {
                    _localSettingsService.SaveSettingAsync(nameof(IslandX), value);
                }
            }
        }
    } = double.NaN;

    public static double IslandY
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                if (!double.IsNaN(value))
                {
                    _localSettingsService.SaveSettingAsync(nameof(IslandY), value);
                }
            }
        }
    } = double.NaN;

    /// <summary>
    /// 上次是用哪种界面：true = 专注模式（岛），false = 主界面。下次启动按这个恢复。
    /// </summary>
    public static bool IslandLastMode
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(IslandLastMode), value);
            }
        }
    }

    /// <summary>
    /// 应用主题
    /// </summary>
    public static ElementTheme Theme
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(Theme), $"{value}");
            }
        }
    }

    public static bool PreviousIsDarkTheme
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(PreviousIsDarkTheme), value);
            }
        }
    }

    /// <summary>
    /// 窗口材质
    /// </summary>
    public static MaterialType Material
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(Material), $"{value}");
            }
        }
    }

    /// <summary>
    /// 窗口失焦背景停止更新
    /// </summary>
    public static bool IsFallBack
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(IsFallBack), value);
            }
        }
    }

    /// <summary>
    /// 不透明度
    /// </summary>
    public static byte LuminosityOpacity
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(LuminosityOpacity), value);
            }
        }
    }

    /// <summary>
    /// 窗口背景颜色
    /// </summary>
    public static Color TintColor
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(TintColor), value);
            }
        }
    }

    /// <summary>
    /// 是否显示歌词背景
    /// </summary>
    public static bool IsWindowBackgroundFollowsCover
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(
                    nameof(IsWindowBackgroundFollowsCover),
                    value
                );
            }
        }
    }

    /// <summary>
    /// 是否在全屏模式下自动隐藏播放控制栏
    /// </summary>
    public static bool IsAutoHidePlaybackControlBar
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(IsAutoHidePlaybackControlBar), value);
            }
        }
    }

    /// <summary>
    /// 是否启用均衡器
    /// </summary>
    public static bool IsEqualizerOn
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(IsEqualizerOn), value);
            }
        }
    }

    /// <summary>
    /// 使用一起移动附近的滑块
    /// </summary>
    public static bool IsMoveNearby
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(IsMoveNearby), value);
            }
        }
    }
    /// <summary>
    /// 均衡器五段增益 (dB), 依次为 62Hz / 250Hz / 1kHz / 4kHz / 16kHz
    /// </summary>
    public static double[] EqualizerBands
    {
        get;
        set
        {
            field = value;
            _localSettingsService.SaveSettingAsync(nameof(EqualizerBands), value);
        }
    } = [0, 0, 0, 0, 0];

    /// <summary>
    /// 上一次用的均衡器预设 (0 为自定义)
    /// </summary>
    public static int EqualizerPreset
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(EqualizerPreset), value);
            }
        }
    } = 0;
    /// <summary>
    /// 专注模式今日已累计的播放秒数
    /// </summary>
    public static int IslandFocusSeconds
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(IslandFocusSeconds), value);
            }
        }
    } = 0;

    /// <summary>
    /// 专注秒数所属日期（本地 yyyy-MM-dd），跨天自动归零
    /// </summary>
    public static string IslandFocusDate
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(IslandFocusDate), value);
            }
        }
    } = "";

    /// <summary>
    /// 灵动岛位置是否已保存（NaN 表示从未拖动过）
    /// </summary>
    public static bool IslandPositionSaved
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _localSettingsService.SaveSettingAsync(nameof(IslandPositionSaved), value);
            }
        }
    }

    public static bool HasIslandPosition => IslandPositionSaved && !double.IsNaN(IslandX) && !double.IsNaN(IslandY);

    #endregion

    public static async Task InitializeAsync()
    {
        try
        {
            await InitializeCacheSettingsAsync();
            NotFirstUsed = await _localSettingsService.ReadSettingAsync<bool>(nameof(NotFirstUsed));
            IsLoudnessNormalizationEnabled = await _localSettingsService.ReadSettingAsync<bool>(nameof(IsLoudnessNormalizationEnabled));
            var targetLufs = await _localSettingsService.ReadSettingAsync<double>(nameof(LoudnessTargetLufs));
            LoudnessTargetLufs = targetLufs is >= -30 and <= -5 ? targetLufs : -18;
            var albumGap = await _localSettingsService.ReadSettingAsync<double>(nameof(AlbumBoundaryGapSeconds));
            AlbumBoundaryGapSeconds = double.IsFinite(albumGap) ? albumGap : 0;
            IsExclusiveMode = await _localSettingsService.ReadSettingAsync<bool>(
                nameof(IsExclusiveMode)
            );
            IsOnlyAddSpecificFolder = await _localSettingsService.ReadSettingAsync<bool>(
                nameof(IsOnlyAddSpecificFolder)
            );
            FontFamily = new(
                await _localSettingsService.ReadSettingAsync<string>(nameof(FontFamily))
                    ?? "Microsoft YaHei"
            );
            var lyricPageCurrentFontSize = await _localSettingsService.ReadSettingAsync<double>(
                nameof(LyricPageCurrentFontSize)
            );
            LyricPageCurrentFontSize =
                lyricPageCurrentFontSize == 0 ? 50 : lyricPageCurrentFontSize;
            var lyricPageNotCurrentFontSize = await _localSettingsService.ReadSettingAsync<double>(
                nameof(LyricPageNotCurrentFontSize)
            );
            LyricPageNotCurrentFontSize =
                lyricPageNotCurrentFontSize == 0
                    ? LyricPageCurrentFontSize * 0.4
                    : lyricPageNotCurrentFontSize;
            var fontWeight = await _localSettingsService.ReadSettingAsync<ushort>(
                nameof(LyricPageFontWeight)
            );
            LyricPageFontWeight =
                fontWeight == 0 ? FontWeights.Normal : FontHelper.ConvertToFontWeight(fontWeight);
            GlobalLyricOffset = await _localSettingsService.ReadSettingAsync<int>(
                nameof(GlobalLyricOffset)
            );
            var themeName = await _localSettingsService.ReadSettingAsync<string>(nameof(Theme));
            Theme = Enum.TryParse<ElementTheme>(themeName, out var cacheTheme)
                ? cacheTheme
                : ElementTheme.Default;
            var materialName = await _localSettingsService.ReadSettingAsync<string>(
                nameof(Material)
            );
            Material = Enum.TryParse<MaterialType>(materialName, out var cacheMaterial)
                ? cacheMaterial
                : MaterialType.DesktopAcrylic;
            IsWindowBackgroundFollowsCover = await _localSettingsService.ReadSettingAsync<bool>(
                nameof(IsWindowBackgroundFollowsCover)
            );
            IsAutoHidePlaybackControlBar = await _localSettingsService.ReadSettingAsync<bool>(
                nameof(IsAutoHidePlaybackControlBar)
            );

            if (NotFirstUsed)
            {
                PreviousIsDarkTheme = await _localSettingsService.ReadSettingAsync<bool>(
                    nameof(PreviousIsDarkTheme)
                );
                IsFallBack = await _localSettingsService.ReadSettingAsync<bool>(nameof(IsFallBack));
                LuminosityOpacity = await _localSettingsService.ReadSettingAsync<byte>(
                    nameof(LuminosityOpacity)
                );
                TintColor = await _localSettingsService.ReadSettingAsync<Color>(nameof(TintColor));
            }
            else
            {
                IsFallBack = true;
                LuminosityOpacity = 85;
                var darkColor = Color.FromArgb(255, 44, 44, 44);
                var lightColor = Color.FromArgb(255, 252, 252, 252);
                TintColor =
                    App.Current.RequestedTheme == ApplicationTheme.Dark ? darkColor : lightColor;
                IsAutoHidePlaybackControlBar = true;
            }
            InitializedLaterAsync();
        }
        catch { }
    }

    public static void InitializedLaterAsync()
    {
        _ = Task.Run(async () =>
        {
            IsEqualizerOn = await _localSettingsService.ReadSettingAsync<bool>(
                nameof(IsEqualizerOn)
            );
            IsMoveNearby = await _localSettingsService.ReadSettingAsync<bool>(nameof(IsMoveNearby));
            EqualizerBands =
                await _localSettingsService.ReadSettingAsync<double[]>(nameof(EqualizerBands))
                ?? [0, 0, 0, 0, 0];
            if (EqualizerBands.Length != 5)
            {
                EqualizerBands = [0, 0, 0, 0, 0];
            }
            EqualizerPreset = await _localSettingsService.ReadSettingAsync<int>(
                nameof(EqualizerPreset)
            );
            EqualizerPreampDb = await _localSettingsService.ReadSettingAsync<double>(nameof(EqualizerPreampDb));
            EqualizerAutoHeadroom = await _localSettingsService.ReadSettingAsync<bool?>(nameof(EqualizerAutoHeadroom)) ?? true;
            IslandFocusDate = await _localSettingsService.ReadSettingAsync<string>(
                nameof(IslandFocusDate)
            ) ?? "";
            IslandFocusSeconds = await _localSettingsService.ReadSettingAsync<int>(
                nameof(IslandFocusSeconds)
            );
            IslandPositionSaved = await _localSettingsService.ReadSettingAsync<bool>(
                nameof(IslandPositionSaved)
            );
            IslandLastMode = await _localSettingsService.ReadSettingAsync<bool>(
                nameof(IslandLastMode)
            );
            if (IslandPositionSaved)
            {
                var islandX = await _localSettingsService.ReadSettingAsync<double>(nameof(IslandX));
                var islandY = await _localSettingsService.ReadSettingAsync<double>(nameof(IslandY));
                IslandX = islandX;
                IslandY = islandY;
            }
            if (Data.MusicPlayer is not null)
            {
                Data.MusicPlayer.RefreshEqualizer();
            }
        });
    }
}


