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
/// 声音工作室：十段均衡、风格音色和独立的 DJ / 空间效果。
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
        ("Flat", new double[10]),
        ("GuFeng", [1, 2, 2, 1, 0.5, 1, 1.5, 2, 1, 0.5]),
        ("Pop", [1, 2, 2, 1, 0, 0, 1, 2, 2, 2]),
        ("Blues", [2, 2, 1, 0.5, 0.5, 1.5, 2, 2, 1.5, 1]),
        ("RnB", [2, 3, 2, 1, 0, -0.5, 1, 2, 2, 2]),
        ("Vocal", [-1, -1, 0, 1, 2, 3, 3, 2, 1, 0]),
        ("Jazz", [1.5, 1.5, 1, 0.5, 0.5, 1, 1.5, 2, 2, 1.5]),
        ("Rock", [3, 3, 2, 1.5, 0, -0.5, 1, 2, 2.5, 3]),
        ("Electronic", [3, 3, 2, 1, 0, 0, 1, 2, 3, 3]),
        ("Acoustic", [1.5, 1.5, 1, 0.5, 0.5, 1, 1.5, 1.5, 1, 0.5]),
        ("Bass", [4, 4, 3, 2, 1, 0, -0.5, -1, 0, 1]),
        ("Classical", [1.5, 1.5, 1, 0.5, 0.5, 1, 1.5, 1.5, 1, 1]),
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
        ResetButton.Content = "EqualizerDialog_Reset".GetLocalized();
        LoadFromSettings();
        StrongReferenceMessenger.Default.Register(this);
    }

    private void LoadFromSettings()
    {
        _isLoading = true;
        var bands = Settings.EqualizerBands;
        if (bands.Length == 5)
        {
            bands = [bands[0], bands[0], bands[1], bands[1], (bands[1] + bands[2]) / 2,
                bands[2], (bands[2] + bands[3]) / 2, bands[3], bands[4], bands[4]];
            Settings.EqualizerBands = bands;
        }
        if (bands.Length != 10) bands = new double[10];
        var sliders = BandSliders();
        for (var i = 0; i < sliders.Length; i++) sliders[i].Value = double.IsFinite(bands[i]) ? Math.Clamp(bands[i], -12, 12) : 0;
        PreampSlider.Value = Settings.EqualizerPreampDb;
        AutoHeadroomSwitch.IsOn = Settings.EqualizerAutoHeadroom;
        TempoSlider.Value = Data.PlayState.Speed;
        PitchSlider.Value = Data.PlayState.PitchSemitones;
        ReverbSlider.Value = Settings.ReverbMixPercent;

        RebuildPresetList();
        UpdateValues();
        UpdatePreampValue();
        var index = Math.Clamp(Settings.EqualizerPreset, 0, PresetBox.Items.Count - 1);
        var current = CurrentBands();
        // 存的预设和实际增益对不上时，老老实实显示"自定义"
        if (index < _presets.Length && !Matches(current, _presets[index].Gains))
        {
            index = PresetBox.Items.Count - 1;
        }
        else if (index >= _presets.Length && index < PresetBox.Items.Count - 1)
        {
            var savedName = PresetBox.Items[index]?.ToString() ?? string.Empty;
            if (!Settings.EqualizerUserPresets.TryGetValue(savedName, out var savedGains) || !Matches(current, savedGains))
                index = PresetBox.Items.Count - 1;
        }
        PresetBox.SelectedIndex = index;
        UpdateDeleteButton();
        UpdatePresetDescription();
        _isLoading = false;
        // Refresh controls from sanitized state after initializing event handlers.
        UpdateDjValues();
    }

    private void UpdateDjValues()
    {
        TempoValue.Text = $"{Data.PlayState.Speed * 100:0}%";
        PitchValue.Text = string.Format("EqualizerDialog_PitchFormat".GetLocalized(), Data.PlayState.PitchSemitones);
        ReverbValue.Text = $"{Settings.ReverbMixPercent}%";
    }

    private void UpdatePresetDescription()
    {
        var index = PresetBox.SelectedIndex;
        var key = index >= 0 && index < _presets.Length
            ? $"SoundPreset_{_presets[index].Name}_Description"
            : "SoundPreset_Custom_Description";
        PresetDescription.Text = key.GetLocalized();
    }

    private Slider[] BandSliders() => [Band1, Band2, Band3, Band4, Band5, Band6, Band7, Band8, Band9, Band10];

    private TextBlock[] BandValueLabels() => [Value1, Value2, Value3, Value4, Value5, Value6, Value7, Value8, Value9, Value10];

    private double[] CurrentBands() => BandSliders().Select(slider => slider.Value).ToArray();

    private static bool Matches(double[] a, double[] b)
    {
        if (a.Length != b.Length) return false;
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
        var bands = CurrentBands();
        var values = BandValueLabels();
        for (var i = 0; i < bands.Length; i++) values[i].Text = Format(bands[i]);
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

    private void Tempo_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isLoading) return;
        var speed = Math.Clamp(TempoSlider.Value, 0.25, 2);
        Data.PlayState.Speed = speed;
        TempoValue.Text = $"{speed * 100:0}%";
    }

    private void Pitch_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isLoading) return;
        var pitch = Math.Clamp(PitchSlider.Value, -6, 6);
        Data.PlayState.PitchSemitones = pitch;
        PitchValue.Text = string.Format("EqualizerDialog_PitchFormat".GetLocalized(), pitch);
    }

    private void Reverb_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isLoading) return;
        Settings.ReverbMixPercent = Math.Clamp((int)Math.Round(ReverbSlider.Value), 0, 60);
        ReverbValue.Text = $"{Settings.ReverbMixPercent}%";
        Data.MusicPlayer.RefreshSoundField();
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
        var index = PresetBox.Items.Count - 1;
        for (var i = 0; i < _presets.Length; i++)
        {
            if (Matches(current, _presets[i].Gains))
            {
                index = i;
                break;
            }
        }
        if (index == PresetBox.Items.Count - 1)
        {
            var userIndex = _presets.Length;
            foreach (var name in Settings.EqualizerUserPresets.Keys.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (Matches(current, Settings.EqualizerUserPresets[name])) { index = userIndex; break; }
                userIndex++;
            }
        }
        _isLoading = true;
        PresetBox.SelectedIndex = index;
        _isLoading = false;
        Settings.EqualizerPreset = index;
        UpdateDeleteButton();
        UpdatePresetDescription();
        Apply();
    }

    private void Preset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }
        var index = PresetBox.SelectedIndex;
        UpdateDeleteButton();
        UpdatePresetDescription();
        if (index < 0 || index >= PresetBox.Items.Count - 1)
        {
            return;
        }
        _isLoading = true;
        var gains = index < _presets.Length
            ? _presets[index].Gains
            : Settings.EqualizerUserPresets.GetValueOrDefault(PresetBox.Items[index]?.ToString() ?? string.Empty, new double[10]);
        var sliders = BandSliders();
        for (var i = 0; i < sliders.Length; i++) sliders[i].Value = gains[i];
        UpdateValues();
        _isLoading = false;
        Settings.EqualizerPreset = index;
        Apply();
    }

    private void SaveUserPreset_Click(object sender, RoutedEventArgs e)
    {
        var name = UserPresetNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 24 || name.Any(char.IsControl))
        {
            PresetStatus.Text = "EqualizerDialog_PresetNameInvalid".GetLocalized();
            UserPresetNameBox.Focus(FocusState.Programmatic);
            return;
        }
        if (_presets.Select(preset => preset.Name).Append("Custom").Any(builtIn =>
            string.Equals(builtIn, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals($"SoundPreset_{builtIn}".GetLocalized(), name, StringComparison.CurrentCultureIgnoreCase)))
        {
            PresetStatus.Text = "EqualizerDialog_PresetNameReserved".GetLocalized();
            UserPresetNameBox.Focus(FocusState.Programmatic);
            return;
        }

        var presets = new Dictionary<string, double[]>(Settings.EqualizerUserPresets, StringComparer.OrdinalIgnoreCase);
        presets[name] = CurrentBands();
        Settings.EqualizerUserPresets = presets;
        _isLoading = true;
        RebuildPresetList();
        var savedNames = presets.Keys.OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase).ToList();
        PresetBox.SelectedIndex = _presets.Length + savedNames.FindIndex(value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase));
        Settings.EqualizerPreset = PresetBox.SelectedIndex;
        _isLoading = false;
        UpdateDeleteButton();
        UpdatePresetDescription();
        UserPresetNameBox.Text = string.Empty;
        PresetStatus.Text = "EqualizerDialog_PresetSaved".GetLocalized();
    }

    private void RebuildPresetList()
    {
        PresetBox.Items.Clear();
        foreach (var preset in _presets) PresetBox.Items.Add(($"SoundPreset_{preset.Name}").GetLocalized());
        foreach (var name in Settings.EqualizerUserPresets.Keys.OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase))
            PresetBox.Items.Add(name);
        PresetBox.Items.Add("SoundPreset_Custom".GetLocalized());
    }

    private void UpdateDeleteButton() => DeleteUserPresetButton.IsEnabled =
        PresetBox.SelectedIndex >= _presets.Length && PresetBox.SelectedIndex < PresetBox.Items.Count - 1;

    private void DeleteUserPreset_Click(object sender, RoutedEventArgs e)
    {
        if (!DeleteUserPresetButton.IsEnabled) return;
        var name = PresetBox.SelectedItem?.ToString() ?? string.Empty;
        var presets = new Dictionary<string, double[]>(Settings.EqualizerUserPresets, StringComparer.OrdinalIgnoreCase);
        if (!presets.Remove(name)) return;
        Settings.EqualizerUserPresets = presets;
        _isLoading = true;
        RebuildPresetList();
        PresetBox.SelectedIndex = PresetBox.Items.Count - 1;
        Settings.EqualizerPreset = PresetBox.SelectedIndex;
        _isLoading = false;
        UpdateDeleteButton();
        UpdatePresetDescription();
        PresetStatus.Text = "EqualizerDialog_PresetDeleted".GetLocalized();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _isLoading = true;
        foreach (var band in BandSliders()) band.Value = 0;
        PreampSlider.Value = 0;
        AutoHeadroomSwitch.IsOn = true;
        Settings.EqualizerPreampDb = 0;
        Settings.EqualizerAutoHeadroom = true;
        ReverbSlider.Value = 0;
        Settings.ReverbMixPercent = 0;
        PitchSlider.Value = 0;
        Data.PlayState.PitchSemitones = 0;
        TempoSlider.Value = 1;
        Data.PlayState.Speed = 1;
        UpdateValues();
        UpdatePreampValue();
        PresetBox.SelectedIndex = 0;
        _isLoading = false;
        Settings.EqualizerPreset = 0;
        UpdateDjValues();
        UpdateDeleteButton();
        UpdatePresetDescription();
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
        Data.MusicPlayer.RefreshSoundField();
        _isDirty = false;
    }

    public void Receive(ThemeChangeMessage message)
    {
        RequestedTheme = message.IsDarkTheme ? ElementTheme.Dark : ElementTheme.Light;
    }

}
