using System.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using UntamedMusicPlayer.Helpers;
using UntamedMusicPlayer.Messages;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.Services;

namespace UntamedMusicPlayer.Controls;

/// <summary>
/// 五段均衡器：开关 + 五个纵向滑杆 + 几组预设，改完立刻作用到引擎
/// </summary>
public sealed partial class EqualizerDialog
    : ContentDialog,
        INotifyPropertyChanged,
        IRecipient<ThemeChangeMessage>
{
    /// <summary>
    /// 预设顺序与名称，和 Settings.EqualizerPreset 对应；0 号是平直
    /// 多出来的"自定义"由用户自己拖动产生
    /// </summary>
    private static readonly (string Name, double[] Gains)[] _presets =
    [
        ("平直", [0, 0, 0, 0, 0]),
        ("流行", [2, 1, 0, 2, 1]),
        ("人声", [-1, 0, 3, 2, 0]),
        ("低音", [4, 3, 0, -1, 0]),
        ("古典", [1, 1, 2, 1, 1]),
    ];

    private bool _isLoading = true;
    private bool _isDirty;
    private UIElement? _dialogRoot;
    private readonly PointerEventHandler _outsidePointerHandler;

    private void Dialog_Opened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        _dialogRoot = XamlRoot?.Content as UIElement;
        _dialogRoot?.AddHandler(PointerPressedEvent, _outsidePointerHandler, true);
    }

    private void Outside_PointerPressed(object sender, PointerRoutedEventArgs args)
    {
        try
        {
            if (_dialogRoot is null) return;
            var bounds = TransformToVisual(_dialogRoot).TransformBounds(new Rect(0, 0, ActualWidth, ActualHeight));
            if (!bounds.Contains(args.GetCurrentPoint(_dialogRoot).Position)) Hide();
        }
        catch (InvalidOperationException) { }
    }

    private void Dialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        _dialogRoot?.RemoveHandler(PointerPressedEvent, _outsidePointerHandler);
        _dialogRoot = null;
        StrongReferenceMessenger.Default.Unregister<ThemeChangeMessage>(this);
        if (_isDirty) Apply();
    }
    public bool IsEqualizerOn
    {
        get;
        set
        {
            field = value;
            OnPropertyChanged(nameof(IsEqualizerOn));
            Settings.IsEqualizerOn = value;
            Apply();
        }
    } = Settings.IsEqualizerOn;

    public bool IsNormalizationOn
    {
        get => Settings.IsLoudnessNormalizationEnabled;
        set => Settings.IsLoudnessNormalizationEnabled = value;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public EqualizerDialog()
    {
        _outsidePointerHandler = Outside_PointerPressed;
        RequestedTheme = ThemeSelectorService.IsDarkTheme ? ElementTheme.Dark : ElementTheme.Light;
        InitializeComponent();
        LoadFromSettings();
        StrongReferenceMessenger.Default.Register(this);
    }

    private void LoadFromSettings()
    {
        _isLoading = true;
        var bands = Settings.EqualizerBands;
        Band1.Value = bands[0];
        Band2.Value = bands[1];
        Band3.Value = bands[2];
        Band4.Value = bands[3];
        Band5.Value = bands[4];
        PreampSlider.Value = Settings.EqualizerPreampDb;
        AutoHeadroomSwitch.IsOn = Settings.EqualizerAutoHeadroom;

        foreach (var (name, _) in _presets)
        {
            PresetBox.Items.Add(name);
        }
        PresetBox.Items.Add("自定义");
        UpdateValues();
        UpdatePreampValue();
        var index = Math.Clamp(Settings.EqualizerPreset, 0, _presets.Length);
        var current = CurrentBands();
        // 存的预设和实际增益对不上时，老老实实显示"自定义"
        if (index < _presets.Length && !Matches(current, _presets[index].Gains))
        {
            index = _presets.Length;
        }
        PresetBox.SelectedIndex = index;
        _isLoading = false;
    }

    private double[] CurrentBands() =>
        [Band1.Value, Band2.Value, Band3.Value, Band4.Value, Band5.Value];

    private static bool Matches(double[] a, double[] b)
    {
        for (var i = 0; i < a.Length; i++)
        {
            if (Math.Abs(a[i] - b[i]) > 0.01)
            {
                return false;
            }
        }
        return true;
    }

    private void UpdateValues()
    {
        Value1.Text = Format(Band1.Value);
        Value2.Text = Format(Band2.Value);
        Value3.Text = Format(Band3.Value);
        Value4.Text = Format(Band4.Value);
        Value5.Text = Format(Band5.Value);
    }

    private static string Format(double value) =>
        value > 0 ? $"+{value:0.0}" : $"{value:0.0}";

    private void UpdatePreampValue()
    {
        PreampValue.Text = $"{PreampSlider.Value:0.0} dB";
        var effective = IsEqualizerOn
            ? Settings.GetEqualizerEffectivePreampDb(CurrentBands(), PreampSlider.Value, AutoHeadroomSwitch.IsOn)
            : 0;
        EffectivePreampValue.Text = string.Format(
            "EqualizerDialog_EffectivePreampFormat".GetLocalized(), effective);
    }

    private void Preamp_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isLoading) return;
        Settings.EqualizerPreampDb = PreampSlider.Value;
        Apply();
    }

    private void AutoHeadroom_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        Settings.EqualizerAutoHeadroom = AutoHeadroomSwitch.IsOn;
        Apply();
    }

    private void Band_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }
        UpdateValues();
        _isDirty = true;
        // 拖了滑杆就不再认原预设，除非正好又对上
        var current = CurrentBands();
        var index = _presets.Length;
        for (var i = 0; i < _presets.Length; i++)
        {
            if (Matches(current, _presets[i].Gains))
            {
                index = i;
                break;
            }
        }
        _isLoading = true;
        PresetBox.SelectedIndex = index;
        _isLoading = false;
        Settings.EqualizerPreset = index;
        Apply();
    }

    private void Preset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }
        var index = PresetBox.SelectedIndex;
        if (index < 0 || index >= _presets.Length)
        {
            return;
        }
        _isLoading = true;
        var gains = _presets[index].Gains;
        Band1.Value = gains[0];
        Band2.Value = gains[1];
        Band3.Value = gains[2];
        Band4.Value = gains[3];
        Band5.Value = gains[4];
        UpdateValues();
        _isLoading = false;
        Settings.EqualizerPreset = index;
        Apply();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _isLoading = true;
        Band1.Value = 0;
        Band2.Value = 0;
        Band3.Value = 0;
        Band4.Value = 0;
        Band5.Value = 0;
        PreampSlider.Value = 0;
        AutoHeadroomSwitch.IsOn = true;
        Settings.EqualizerPreampDb = 0;
        Settings.EqualizerAutoHeadroom = true;
        UpdateValues();
        UpdatePreampValue();
        PresetBox.SelectedIndex = 0;
        _isLoading = false;
        Settings.EqualizerPreset = 0;
        Apply();
    }

    /// <summary>
    /// 写回设置，并在播放线程应用效果，避免 UI 等待原生开流。
    /// </summary>
    private void Apply()
    {
        if (_isLoading) return;
        Settings.EqualizerBands = CurrentBands();
        UpdatePreampValue();
        Data.MusicPlayer.RefreshEqualizer();
        _isDirty = false;
    }

    public void Receive(ThemeChangeMessage message)
    {
        RequestedTheme = message.IsDarkTheme ? ElementTheme.Dark : ElementTheme.Light;
    }

}
