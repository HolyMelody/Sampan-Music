using UntamedMusicPlayer.Helpers;

namespace UntamedMusicPlayer.ViewModels;

/// <summary>
/// UI-only projection of a validated configuration candidate. It contains display values only;
/// it is never bound to Settings or to playback controls.
/// </summary>
public sealed record SoundStudioPreviewChange(string Field, string CurrentValue, string ProposedValue)
{
    /// <summary>Maps the service's stable field code to a localized, safe display label.</summary>
    public static SoundStudioPreviewChange FromContractValues(string fieldCode, string before, string after)
    {
        var key = fieldCode switch
        {
            "DeviceCategory" => "SoundStudioPreview_Field_DeviceCategory",
            "NormalizationEnabled" => "SoundStudioPreview_Field_NormalizationEnabled",
            "TargetLufs" => "SoundStudioPreview_Field_TargetLufs",
            "TempoRatio" => "SoundStudioPreview_Field_TempoRatio",
            "PitchSemitones" => "SoundStudioPreview_Field_PitchSemitones",
            "ReverbMixPercent" => "SoundStudioPreview_Field_ReverbMixPercent",
            "EqualizerEnabled" => "SoundStudioPreview_Field_EqualizerEnabled",
            "PreampDb" => "SoundStudioPreview_Field_PreampDb",
            "AutoHeadroom" => "SoundStudioPreview_Field_AutoHeadroom",
            "BandsDb" => "SoundStudioPreview_Field_BandsDb",
            "ExclusiveMode" => "SoundStudioPreview_Field_ExclusiveMode",
            "Explanation" => "SoundStudioPreview_Field_Explanation",
            "Events" => "SoundStudioPreview_Field_Events",
            _ => "SoundStudioPreview_Field_Generic",
        };

        return new(key.GetLocalized(), DisplayValue(fieldCode, before), DisplayValue(fieldCode, after));
    }

    private static string DisplayValue(string fieldCode, string value)
    {
        if (fieldCode is "NormalizationEnabled" or "EqualizerEnabled" or "AutoHeadroom" or "ExclusiveMode"
            && bool.TryParse(value, out var enabled))
            return (enabled ? "SoundStudioPreview_Value_On" : "SoundStudioPreview_Value_Off").GetLocalized();
        if (fieldCode == "DeviceCategory")
        {
            var key = value switch
            {
                "headphones" => "SoundStudioPreview_Value_Headphones",
                "speakers" => "SoundStudioPreview_Value_Speakers",
                "car" => "SoundStudioPreview_Value_Car",
                "other" => "SoundStudioPreview_Value_Other",
                _ => null,
            };
            if (key is not null) return key.GetLocalized();
        }
        return value;
    }
}

public sealed record SoundStudioPreviewViewModel(
    Guid Id,
    string Kind,
    long BaseRevision,
    bool CanApply,
    string Explanation,
    IReadOnlyList<SoundStudioPreviewChange> Changes,
    IReadOnlyList<string> Warnings);
