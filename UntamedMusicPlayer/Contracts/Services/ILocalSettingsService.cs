namespace UntamedMusicPlayer.Contracts.Services;

public interface ILocalSettingsService
{
    Task<T?> ReadSettingAsync<T>(string key);

    Task SaveSettingAsync<T>(string key, T value);

    Task<string?> ReadRawJsonSettingAsync(string key);

    Task SaveRawJsonSettingAtomicallyAsync(string key, string json);

    Task SaveRawJsonSettingsAtomicallyAsync(IReadOnlyDictionary<string, string> values);
}
