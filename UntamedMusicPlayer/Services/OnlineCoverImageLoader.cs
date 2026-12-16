using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace UntamedMusicPlayer.Services;

/// <summary>
/// 在线封面下载与解码的共用入口：后台线程取字节（瞬时失败重试一次），
/// 再到 UI 线程按内存流解码；解码失败返回 null，不把空白位图交给上层绑定。
/// 网络失败不落盘、不缓存失败结果，下次访问会重新请求。
/// </summary>
public static class OnlineCoverImageLoader
{
    private const int MaxCoverBytes = 12 * 1024 * 1024;
    private const int MaxAttempts = 3;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);
    private static readonly ILogger Logger = LoggingService.CreateLogger(nameof(OnlineCoverImageLoader));
    private static readonly HttpClient HttpClient = new(
        new HttpClientHandler
        {
            AutomaticDecompression =
                DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            AllowAutoRedirect = true,
        }
    ) { Timeout = RequestTimeout };

    /// <summary>
    /// 下载指定封面 URL 的原始字节；失败返回 null（不落盘、不缓存失败结果）。
    /// </summary>
    public static async Task<byte[]?> LoadBytesAsync(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        if (
            !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        )
        {
            return null;
        }

        using var timeout = new CancellationTokenSource(RequestTimeout);

        // 瞬时网络抖动给几次重试；取消、协议错误、超限均不重试。
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            try
            {
                using var response = await HttpClient
                    .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is > MaxCoverBytes)
                {
                    return null;
                }

                await using var content = await response.Content.ReadAsStreamAsync(timeout.Token)
                    .ConfigureAwait(false);
                using var memory = new MemoryStream();
                var chunk = new byte[64 * 1024];
                while (true)
                {
                    var read = await content.ReadAsync(chunk, timeout.Token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }
                    if (memory.Length + read > MaxCoverBytes)
                    {
                        return null;
                    }
                    memory.Write(chunk, 0, read);
                }

                return memory.Length == 0 ? null : memory.ToArray();
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex)
            {
                // 只记到路径为止：封面地址的查询串里带着音源令牌，不能进日志。
                Logger.LogInformation(ex, $"下载在线封面失败: {uri.Scheme}://{uri.Authority}{uri.AbsolutePath}（第 {attempt + 1} 次）");
                if (attempt == MaxAttempts - 1)
                {
                    return null;
                }
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(400 * (attempt + 1)), timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 下载指定封面 URL 并解码为位图；失败返回 null。
    /// </summary>
    public static async Task<BitmapImage?> LoadAsync(string? url)
    {
        var bytes = await LoadBytesAsync(url).ConfigureAwait(false);
        if (bytes is not { Length: > 0 })
        {
            return null;
        }

        var dispatcher = App.MainWindow?.DispatcherQueue;
        if (dispatcher is null)
        {
            return null;
        }

        var tcs = new TaskCompletionSource<BitmapImage?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    using var imageStream = new InMemoryRandomAccessStream();
                    await imageStream.WriteAsync(bytes.AsBuffer());
                    imageStream.Seek(0);

                    var bitmap = new BitmapImage();
                    await bitmap.SetSourceAsync(imageStream);
                    if (bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0)
                    {
                        tcs.TrySetResult(null);
                        return;
                    }

                    tcs.TrySetResult(bitmap);
                }
                catch (Exception ex)
                {
                    Logger.LogInformation(ex, "解码在线封面失败");
                    tcs.TrySetResult(null);
                }
            }))
        {
            return null;
        }

        return await tcs.Task;
    }
}
