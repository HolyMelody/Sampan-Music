using System.Text;
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UntamedMusicPlayer.Contracts.Services;
using UntamedMusicPlayer.Helpers;
using UntamedMusicPlayer.Models;
using Windows.Storage;
using ZLogger;

namespace UntamedMusicPlayer.Services;

/// <summary>
/// 本地设置. 值统一按字符串存, 读写都不抛异常, 写盘串行化并原子替换,
/// 避免多个保存同时在写同一个文件导致的占用与崩溃.
/// </summary>
public sealed class LocalSettingsService : ILocalSettingsService
{
    private static readonly ILogger _logger = LoggingService.CreateLogger<LocalSettingsService>();

    private const string _defaultApplicationDataFolder = "UntamedMusicPlayer/ApplicationData";
    private const string _defaultLocalSettingsFile = "LocalSettings.json";

    private readonly LocalSettingsOptions _options;

    private readonly string _localApplicationData = Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData
    );
    private readonly string _applicationDataFolder;
    private readonly string _localsettingsFile;

    private Dictionary<string, string> _settings;

    /// <summary>
    /// 写盘串行锁, 避免并发写同一个文件
    /// </summary>
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _initializeLock = new(1, 1);
    private readonly ConcurrentDictionary<string, long> _keyGenerations = new();
    // Order is assigned before the first await, not when a batch finishes.
    private long _writeRequestOrder;

    private bool _isInitialized;
    private Exception? _loadFailure;
    private const string SoundTransactionKey = "SampanAIConfigurationTransaction";

    public LocalSettingsService(IOptions<LocalSettingsOptions> options)
    {
        _options = options.Value;

        _applicationDataFolder = Path.Combine(
            _localApplicationData,
            _options.ApplicationDataFolder ?? _defaultApplicationDataFolder
        );
        _localsettingsFile = _options.LocalSettingsFile ?? _defaultLocalSettingsFile;

        _settings = [];
    }

    private async Task InitializeAsync()
    {
        await _initializeLock.WaitAsync();
        try
        {
        if (_isInitialized)
        {
            return;
        }
        var path = Path.Combine(_applicationDataFolder, _localsettingsFile);
        if (File.Exists(path))
        {
            try
            {
                var json = File.ReadAllText(path);
                var loaded = await Json.ToObjectAsync<Dictionary<string, string>>(json);
                if (loaded is not null)
                {
                    _settings = loaded;
                }
            }
            catch (Exception ex)
            {
                // 文件坏了就当作空设置, 不让它把整个程序顶下来
                _logger.ZLogError(ex, $"读取本地设置失败, 已回落为空设置");
                _settings = [];
                _loadFailure = ex;
            }
        }

        _isInitialized = true;
        }
        finally { _initializeLock.Release(); }
    }

    public async Task<T?> ReadSettingAsync<T>(string key)
    {
        try
        {
            if (RuntimeHelper.IsMSIX)
            {
                if (ApplicationData.Current.LocalSettings.Values.TryGetValue(SoundTransactionKey, out var batch)
                    && batch is ApplicationDataCompositeValue composite && composite.TryGetValue(key, out var saved))
                    return await Json.ToObjectAsync<T>((string)saved);
                if (ApplicationData.Current.LocalSettings.Values.TryGetValue(key, out var obj))
                {
                    return await Json.ToObjectAsync<T>((string)obj);
                }
                return default;
            }

            await InitializeAsync();

            var text = _settings.GetValueOrDefault(key);
            if (string.IsNullOrEmpty(text))
            {
                return default;
            }
            return await Json.ToObjectAsync<T>(text);
        }
        catch (Exception ex)
        {
            _logger.ZLogError(ex, $"读取设置失败: {key}");
            return default;
        }
    }

    public async Task SaveSettingAsync<T>(string key, T? value)
    {
        var generation = Interlocked.Increment(ref _writeRequestOrder);
        if (value is null)
        {
            return;
        }
        try
        {
            var text = await Json.StringifyAsync(value);

            if (RuntimeHelper.IsMSIX)
            {
                await _writeLock.WaitAsync();
                try
                {
                if (_keyGenerations.GetOrAdd(key, 0) > generation) return;
                if (ApplicationData.Current.LocalSettings.Values.TryGetValue(SoundTransactionKey, out var batch)
                    && batch is ApplicationDataCompositeValue composite && composite.ContainsKey(key))
                {
                    var replacement = new ApplicationDataCompositeValue();
                    foreach (var pair in composite) replacement[pair.Key] = pair.Value;
                    replacement[key] = text;
                    ApplicationData.Current.LocalSettings.Values[SoundTransactionKey] = replacement;
                    _keyGenerations[key] = generation;
                    return;
                }
                ApplicationData.Current.LocalSettings.Values[key] = text;
                _keyGenerations[key] = generation;
                return;
                }
                finally { _writeLock.Release(); }
            }

            await InitializeAsync();

            await _writeLock.WaitAsync();
            try
            {
                if (_keyGenerations.GetOrAdd(key, 0) > generation) return;
                _settings[key] = text;
                var snapshot = await Json.StringifyAsync(_settings);
                await Task.Run(() => WriteSnapshot(snapshot));
                _keyGenerations[key] = generation;
            }
            finally
            {
                _writeLock.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.ZLogError(ex, $"保存设置失败: {key}");
        }
    }

    /// <summary>Reads a versioned, application-owned JSON value without masking corrupt content as a missing value.</summary>
    public async Task<string?> ReadRawJsonSettingAsync(string key)
    {
        if (RuntimeHelper.IsMSIX)
        {
            await _writeLock.WaitAsync();
            try
            {
            if (ApplicationData.Current.LocalSettings.Values.TryGetValue(SoundTransactionKey, out var batch)
                && batch is ApplicationDataCompositeValue composite && composite.TryGetValue(key, out var saved))
                return saved as string;
            return ApplicationData.Current.LocalSettings.Values.TryGetValue(key, out var value) ? value as string : null;
            }
            finally { _writeLock.Release(); }
        }

        await InitializeAsync();
        if (_loadFailure is not null) throw new InvalidDataException("Local settings are corrupt; the original file was preserved.", _loadFailure);
        await _writeLock.WaitAsync();
        try { return _settings.GetValueOrDefault(key); }
        finally { _writeLock.Release(); }
    }

    /// <summary>Atomically replaces one JSON setting and propagates persistence errors to transactional callers.</summary>
    public Task SaveRawJsonSettingAtomicallyAsync(string key, string json) =>
        SaveRawJsonSettingsAtomicallyAsync(new Dictionary<string, string> { [key] = json });

    public async Task SaveRawJsonSettingsAtomicallyAsync(IReadOnlyDictionary<string, string> values)
    {
        var generation = Interlocked.Increment(ref _writeRequestOrder);
        foreach (var pair in values)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pair.Key);
            using (JsonDocument.Parse(pair.Value)) { }
        }

        if (RuntimeHelper.IsMSIX)
        {
            await _writeLock.WaitAsync();
            try
            {
            RejectSupersededBatch(values, generation);
            // One composite replacement is the packaged equivalent of one file replacement.
            var replacement = new ApplicationDataCompositeValue();
            if (ApplicationData.Current.LocalSettings.Values.TryGetValue(SoundTransactionKey, out var old)
                && old is ApplicationDataCompositeValue composite)
                foreach (var pair in composite) replacement[pair.Key] = pair.Value;
            foreach (var pair in values) replacement[pair.Key] = pair.Value;
            ApplicationData.Current.LocalSettings.Values[SoundTransactionKey] = replacement;
            foreach (var pair in values) _keyGenerations[pair.Key] = generation;
            return;
            }
            finally { _writeLock.Release(); }
        }

        await InitializeAsync();
        await _writeLock.WaitAsync();
        var previous = new Dictionary<string, string>(_settings);
        try
        {
            RejectSupersededBatch(values, generation);
            foreach (var pair in values) _settings[pair.Key] = pair.Value;
            var snapshot = await Json.StringifyAsync(_settings);
            await Task.Run(() => WriteSnapshotStrict(snapshot));
            foreach (var pair in values) _keyGenerations[pair.Key] = generation;
        }
        catch
        {
            _settings = previous;
            throw;
        }
        finally { _writeLock.Release(); }
    }

    // Caller holds _writeLock. Never silently apply only part of an obsolete transaction.
    private void RejectSupersededBatch(IReadOnlyDictionary<string, string> values, long generation)
    {
        if (values.Keys.Any(key => _keyGenerations.GetOrAdd(key, 0) > generation))
            throw new InvalidOperationException("The settings batch was superseded by a newer write.");
    }

    private void WriteSnapshotStrict(string content)
    {
        if (_loadFailure is not null) throw new InvalidDataException("Local settings are corrupt; refusing to overwrite the original file.", _loadFailure);
        Directory.CreateDirectory(_applicationDataFolder);
        var path = Path.Combine(_applicationDataFolder, _localsettingsFile);
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, content, Encoding.UTF8);
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, path, true);
                    return;
                }
                catch (IOException) when (attempt < 5)
                {
                    Thread.Sleep(60 * (attempt + 1));
                }
            }
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    /// <summary>
    /// 先写自己的临时文件再整体替换, 写到一半被杀也不会留下半个 JSON.
    /// 替换被占用时退避重试, 仍失败就记一笔, 不影响程序继续跑.
    /// </summary>
    private void WriteSnapshot(string content)
    {
        if (_loadFailure is not null) return;
        try
        {
            Directory.CreateDirectory(_applicationDataFolder);
            var path = Path.Combine(_applicationDataFolder, _localsettingsFile);
            var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tempPath, content, Encoding.UTF8);

            for (var attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    File.Move(tempPath, path, true);
                    return;
                }
                catch (IOException) when (attempt < 5)
                {
                    Thread.Sleep(60 * (attempt + 1));
                }
            }

            try
            {
                File.Delete(tempPath);
            }
            catch { }
            _logger.ZLogWarning($"替换本地设置文件失败, 本次改动未落盘");
        }
        catch (Exception ex)
        {
            _logger.ZLogError(ex, $"写入本地设置文件失败");
        }
    }
}
