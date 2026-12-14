using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using UntamedMusicPlayer.Contracts.Services;
using Windows.UI;
using ZLinq;
using ZLogger;

namespace UntamedMusicPlayer.Services;

/// <summary>
/// 使用 Windows 图像解码器缩采样封面，再通过颜色直方图提取主色调。
/// </summary>
public sealed class ColorExtractionService : IColorExtractionService
{
    private const int MaxImageBytes = 16 * 1024 * 1024;
    private static readonly HttpClient ImageClient = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly ILogger _logger = LoggingService.CreateLogger<ColorExtractionService>();

    /// <summary>
    /// 从字节数组中提取主色调
    /// </summary>
    /// <param name="imageBytes">图像字节数组</param>
    /// <param name="maxColors">最大颜色数量</param>
    /// <returns>主色调列表</returns>
    public async Task<List<Color>> ExtractColorsAsync(byte[] imageBytes, int maxColors = 8)
    {
        if (imageBytes.Length == 0 || imageBytes.Length > MaxImageBytes || maxColors <= 0)
        {
            return [];
        }

        try
        {
            return await ExtractPaletteAsync(imageBytes, Math.Clamp(maxColors, 1, 16));
        }
        catch (Exception ex)
        {
            _logger.ZLogInformation(ex, $"从字节数组中提取颜色失败");
            return []; // 返回空列表而不是抛出异常
        }
    }

    /// <summary>
    /// 从URL中提取主色调
    /// </summary>
    /// <param name="imageUrl">图像URL</param>
    /// <param name="maxColors">最大颜色数量</param>
    /// <returns>主色调列表</returns>
    public async Task<List<Color>> ExtractColorsAsync(string imageUrl, int maxColors = 8)
    {
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var response = await ImageClient.GetAsync(imageUrl, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxImageBytes) return [];
            await using var input = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await input.ReadAsync(buffer, deadline.Token)) > 0)
            {
                if (output.Length + read > MaxImageBytes) return [];
                output.Write(buffer, 0, read);
            }
            return await ExtractColorsAsync(output.ToArray(), maxColors);
        }
        catch (Exception ex)
        {
            _logger.ZLogInformation(ex, $"从URL{imageUrl}提取颜色失败");
            return [];
        }
    }

    /// <summary>
    /// 生成渐变色配置
    /// </summary>
    /// <param name="colors">颜色列表</param>
    /// <returns>渐变色配置</returns>
    public GradientConfig GenerateGradient(List<Color> colors)
    {
        if (colors.Count == 0)
        {
            return new GradientConfig([Color.FromArgb(255, 44, 44, 44)], -45);
        }

        // 按亮度排序
        var sortedColors = colors.AsValueEnumerable().OrderBy(CalculateLuminance).ToArray();

        // 选择中间的颜色用于渐变
        var count = Math.Min(sortedColors.Length, 4);
        var startIndex = Math.Max(0, (sortedColors.Length - count) / 2);
        var gradientColors = sortedColors.AsValueEnumerable().Skip(startIndex).Take(count).ToList();

        return new GradientConfig(gradientColors, -45);
    }

    /// <summary>
    /// 计算强调色（最突出的颜色）
    /// </summary>
    /// <param name="colors">颜色列表</param>
    /// <returns>强调色</returns>
    public Color CalculateAccentColor(List<Color> colors)
    {
        if (colors.Count == 0)
        {
            return Color.FromArgb(255, 0, 120, 215); // 默认蓝色
        }

        // 选择饱和度和亮度适中的颜色作为强调色
        return colors
            .AsValueEnumerable()
            .OrderByDescending(color =>
                CalculateSaturation(color) * (1 - Math.Abs(CalculateLuminance(color) - 0.5))
            )
            .First();
    }

    private static async Task<List<Color>> ExtractPaletteAsync(byte[] imageBytes, int maxColors)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(imageBytes.AsBuffer());
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0 ||
            (ulong)decoder.PixelWidth * decoder.PixelHeight > 64_000_000) return [];
        var scale = Math.Min(1, 96.0 / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1u, (uint)(decoder.PixelWidth * scale)),
            ScaledHeight = Math.Max(1u, (uint)(decoder.PixelHeight * scale)),
            InterpolationMode = BitmapInterpolationMode.Linear,
        };
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
            transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        return ExtractPalette(data.DetachPixelData(), maxColors);
    }

    internal static List<Color> ExtractPalette(byte[] pixels, int maxColors)
    {
        var buckets = new Dictionary<int, (long R, long G, long B, int Count)>();
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            var b = pixels[i]; var g = pixels[i + 1]; var r = pixels[i + 2];
            if (pixels[i + 3] < 128 || (r > 245 && g > 245 && b > 245)) continue;
            var key = ((r >> 4) << 8) | ((g >> 4) << 4) | (b >> 4);
            var bin = buckets.GetValueOrDefault(key);
            buckets[key] = (bin.R + r, bin.G + g, bin.B + b, bin.Count + 1);
        }
        return buckets.Values.OrderByDescending(bin => bin.Count).Take(Math.Clamp(maxColors, 0, 16))
            .Select(bin => Color.FromArgb(255, (byte)(bin.R / bin.Count),
                (byte)(bin.G / bin.Count), (byte)(bin.B / bin.Count))).ToList();
    }

    private static double CalculateLuminance(Color color)
    {
        var r = color.R / 255.0;
        var g = color.G / 255.0;
        var b = color.B / 255.0;

        return 0.299 * r + 0.587 * g + 0.114 * b;
    }

    private static double CalculateSaturation(Color color)
    {
        var r = color.R / 255.0;
        var g = color.G / 255.0;
        var b = color.B / 255.0;

        var max = Math.Max(Math.Max(r, g), b);
        var min = Math.Min(Math.Min(r, g), b);

        return max == 0 ? 0 : (max - min) / max;
    }
}

/// <summary>
/// 渐变配置
/// </summary>
public sealed record GradientConfig(List<Color> Colors, double Angle);
