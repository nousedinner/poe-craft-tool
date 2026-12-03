using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media.Imaging;
using ShiKe.Services.Updates;

namespace ShiKe.Services;

/// <summary>广告条目（对齐 Python 版 ads.json 数据结构）。</summary>
public sealed class AdItem
{
    public string Location { get; init; } = "";  // "top" | "bottom"
    public string Type { get; init; } = "";      // "text"
    public string Text { get; init; } = "";
    public string? Style { get; init; }
    public string? Link { get; init; }
    public Uri? ImageUrl { get; init; }
    public string? ImageAlt { get; init; }
    public AdTextStyle? TextStyle { get; init; }
}

public sealed record AdTextStyle(string? FontFamily, double? FontSize, uint? Color, bool Bold, bool Italic, bool Underline);

/// <summary>版本检查结果。</summary>
public sealed record VersionCheckResult(string Latest, string DownloadUrl)
{
    public UpdateManifest? Manifest { get; init; }
    public string? VerificationError { get; init; }
}

/// <summary>
/// 网络服务（对齐 Python 版 main.py _send_daily_ping）：
/// - 版本检查：GET version.json → 新版返回 (latest, url)，宿主强制更新弹窗
/// - 签到上报：POST api/send —— payload 为 Python 实际发送的嵌套格式
///   {type:"event", payload:{website,url,hostname:"拾刻",language, screen:"1920x1080", title:"拾刻启动", event:"pageview"}}
///   ⚠️ 勿改成 ARCHITECTURE 早期写的 Umami 平铺格式（文档错误，以源码为准）
/// - 广告拉取：GET ads.json，文字可附加样式与同站图片。
/// 版本检查 10s、签到和广告 5s 超时；失败静默处理，不阻塞窗口首帧。
/// </summary>
public sealed class NetworkService : IDisposable
{
    private static readonly Uri BaseUri = new("https://open.cancanneed.top");
    private static readonly TimeSpan VersionCheckTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan NetworkRequestTimeout = TimeSpan.FromSeconds(5);
    internal const int MaxResponseBytes = 1024 * 1024;
    private const int MaxAdImageDimension = 4096;
    private const int MaxAdImagePixels = 4 * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly HttpClient _adImages;
    private readonly Action<string> _log;
    private bool _disposed;

    public NetworkService() : this(new HttpClientHandler(), Diag.Log) { }

    // 验证可以注入虚拟 HTTP 处理器与日志，不接触真实服务或用户日志。
    internal NetworkService(HttpMessageHandler handler, Action<string> log, HttpMessageHandler? adImageHandler = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(log);
        // 所有请求在调用点设置可区分的期限，JSON 响应体读取也包含在内。
        _http = CreateClient(handler);
        _adImages = CreateClient(adImageHandler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        _log = log;
    }

    private static HttpClient CreateClient(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Mozilla/5.0 poe-craft-tool/{CurrentVersion.ToString(3)}");
        return client;
    }

    /// <summary>当前程序版本（csproj Version 单一来源）。</summary>
    public static Version CurrentVersion => AppIdentity.Version;

    /// <summary>版本检查。null = 已最新或请求失败；非 null = 需更新（latest, url）。</summary>
    public async Task<VersionCheckResult?> CheckVersionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(await ReadJsonTextAsync("/version.json", cancellationToken, VersionCheckTimeout).ConfigureAwait(false));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("版本数据顶层必须是对象");
            // 出现签名封套时，必须先验签和绑定字段；未验证的根latest不能决定是否跳过验证。
            if (doc.RootElement.TryGetProperty("autoUpdate", out _))
            {
                try
                {
                    var manifest = UpdateManifest.Verify(doc.RootElement.GetRawText(), ReleaseTrust.PublicKeyPem, ReleaseTrust.KeyId);
                    if (manifest.Version > CurrentVersion)
                        return new VersionCheckResult(manifest.VersionText, manifest.ManualUrl) { Manifest = manifest };
                    return null;
                }
                catch (Exception error) when (error is InvalidDataException or System.Security.Cryptography.CryptographicException)
                {
                    LogFailure("新版清单验证", error, VersionCheckTimeout);
                    return new VersionCheckResult("未验证", UpdateManifest.OfficialManualUrl)
                        { VerificationError = "更新清单验证失败，已禁止下载和替换。请稍后重试或联系维护者。" };
                }
            }
            var latest = ReadString(doc.RootElement, "latest");
            if (!Version.TryParse(latest, out var version))
                throw new InvalidDataException("版本数据缺少有效的 latest 版本号");
            // 未升级发布协议的服务端保留原数字版本比较与人工更新入口。
            if (version > CurrentVersion)
            {
                if (!BrowserLauncher.TryNormalize(ReadString(doc.RootElement, "url"), out var url))
                    throw new InvalidDataException("新版缺少有效下载地址，已跳过强制更新");
                return new VersionCheckResult(latest!, url);
            }
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            LogFailure("版本检查", ex, VersionCheckTimeout);
            return null; // 网络失败静默跳过（Python 行为）
        }
    }

    /// <summary>签到上报（pageview），静默失败。</summary>
    public async Task SendPingAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(NetworkRequestTimeout);
            using var content = new StringContent(CreatePingPayload().ToJsonString(), Encoding.UTF8, "application/json");
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(BaseUri, "/api/send")) { Content = content };
            using var resp = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            LogFailure("启动统计", ex, NetworkRequestTimeout); // 不弹窗，不增加任何上报字段。
        }
    }

    internal static bool NeedsUpdate(string? latest, Version current)
        => Version.TryParse(latest, out var latestVersion) && latestVersion > current;

    /// <summary>固定匿名 pageview 载荷；不得加入机器名、账号、真实屏幕、游戏或剪贴板数据。</summary>
    internal static JsonObject CreatePingPayload() => new()
    {
        ["type"] = "event",
        ["payload"] = new JsonObject
        {
            ["website"] = "0c4520ad-ae66-4453-a901-7bdfef3c4b44",
            ["url"] = "/app/poe-craft-tool",
            ["hostname"] = "拾刻",
            ["language"] = "zh-CN",
            ["screen"] = "1920x1080",
            ["title"] = "拾刻启动",
            ["event"] = "pageview",
        },
    };

    /// <summary>拉取广告。失败返回空列表（UI 显示"广告位招租"占位）。</summary>
    public async Task<List<AdItem>> FetchAdsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(await ReadJsonTextAsync("/ads.json", cancellationToken, NetworkRequestTimeout).ConfigureAwait(false));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("广告数据顶层必须是对象");
            var ads = new List<AdItem>();
            if (doc.RootElement.TryGetProperty("ads", out var arr))
            {
                if (arr.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("ads 必须是数组");
                var skipped = 0;
                foreach (var el in arr.EnumerateArray())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (el.ValueKind != JsonValueKind.Object) { skipped++; continue; }
                    var location = ReadString(el, "location");
                    var type = ReadString(el, "type");
                    var text = ReadString(el, "text");
                    if (location is not ("top" or "bottom") || type != "text" || string.IsNullOrWhiteSpace(text))
                    { skipped++; continue; }
                    var link = ReadString(el, "link");
                    if (!string.IsNullOrWhiteSpace(link) && !BrowserLauncher.TryNormalize(link, out link))
                    { link = null; skipped++; }
                    var image = ReadString(el, "imageUrl");
                    var imageUrl = !string.IsNullOrWhiteSpace(image) &&
                        Uri.TryCreate(BaseUri, image, out var candidate) && IsAdImageUrl(candidate) ? candidate : null;
                    if (!string.IsNullOrWhiteSpace(image) && imageUrl is null) skipped++;
                    ads.Add(new AdItem
                    {
                        Location = location,
                        Type = type,
                        Text = text,
                        Style = ReadString(el, "style"),
                        Link = link,
                        ImageUrl = imageUrl,
                        ImageAlt = ReadString(el, "imageAlt"),
                        TextStyle = ReadAdTextStyle(el),
                    });
                }
                if (skipped > 0) _log($"[网络] 广告包含 {skipped} 项无效条目或地址，已忽略无效部分");
            }
            return ads;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            LogFailure("广告获取", ex, NetworkRequestTimeout);
            return [];
        }
    }

    private static string? ReadString(JsonElement obj, string key)
        => obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static AdTextStyle? ReadAdTextStyle(JsonElement ad)
    {
        if (!ad.TryGetProperty("textStyle", out var style) || style.ValueKind != JsonValueKind.Object) return null;
        var font = ReadString(style, "fontFamily")?.Trim();
        if (font is not { Length: > 0 and <= 64 } ||
            !font.All(character => char.IsLetterOrDigit(character) || character is ' ' or '-' or '.' or '\'' or '_'))
            font = null;
        double? size = style.TryGetProperty("fontSize", out var number) && number.ValueKind == JsonValueKind.Number &&
            number.TryGetDouble(out var parsedSize) && parsedSize is >= 8 and <= 24 ? parsedSize : null;
        var colorCode = ReadString(style, "color");
        uint? color = colorCode is { Length: 7 } && colorCode[0] == '#' &&
            uint.TryParse(colorCode.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb)
            ? rgb : null;
        return new AdTextStyle(font, size, color, IsEnabled("bold"), IsEnabled("italic"), IsEnabled("underline"));

        bool IsEnabled(string key) => style.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
    }

    private static bool IsAdImageUrl(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IdnHost.Equals(BaseUri.IdnHost, StringComparison.OrdinalIgnoreCase) && uri.Port == BaseUri.Port &&
        string.IsNullOrEmpty(uri.UserInfo);

    internal async Task<BitmapSource?> FetchAdImageAsync(Uri? url, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (url is null || !IsAdImageUrl(url)) return null;
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(NetworkRequestTimeout);
            // 图片请求使用独立客户端，重定向由响应失败处理，始终保留文字回退。
            using var response = await _adImages.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var buffer = new MemoryStream();
            await ReadResponseAsync(response.Content, buffer, timeout.Token).ConfigureAwait(false);
            var image = DecodeAdImage(buffer);
            timeout.Token.ThrowIfCancellationRequested();
            return image;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            LogFailure("广告图片获取", error, NetworkRequestTimeout);
            return null;
        }
    }

    private static BitmapSource DecodeAdImage(MemoryStream stream)
    {
        Span<byte> signature = stackalloc byte[8];
        stream.ReadExactly(signature);
        stream.Position = 0;
        const BitmapCreateOptions options = BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.DelayCreation;
        BitmapDecoder decoder = signature switch
        {
            [137, 80, 78, 71, 13, 10, 26, 10] => new PngBitmapDecoder(stream, options, BitmapCacheOption.OnDemand),
            [255, 216, 255, ..] => new JpegBitmapDecoder(stream, options, BitmapCacheOption.OnDemand),
            _ => throw new InvalidDataException("广告图片须为 PNG 或 JPEG"),
        };
        var frame = decoder.Frames[0];
        if (frame.PixelWidth > MaxAdImageDimension || frame.PixelHeight > MaxAdImageDimension ||
            (long)frame.PixelWidth * frame.PixelHeight > MaxAdImagePixels)
            throw new InvalidDataException("广告图片像素尺寸超出上限");

        // 拷贝像素后关闭响应流，冻结图像以便从后台线程交给窗口。
        var image = new WriteableBitmap(frame);
        image.Freeze();
        return image;
    }

    private async Task<string> ReadJsonTextAsync(string path, CancellationToken cancellationToken, TimeSpan requestTimeout)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        // ResponseHeadersRead 不覆盖后续读取；同一期限须覆盖响应头和完整响应体。
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(requestTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(BaseUri, path));
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var buffer = new MemoryStream();
        await ReadResponseAsync(response.Content, buffer, timeout.Token).ConfigureAwait(false);
        using var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static async Task ReadResponseAsync(HttpContent content, MemoryStream buffer, CancellationToken token)
    {
        if (content.Headers.ContentLength > MaxResponseBytes)
            throw new InvalidDataException("服务响应超过 1MB，已忽略异常数据");
        using var stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var bytes = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(bytes, token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
                throw new InvalidDataException("服务响应超过 1MB，已忽略异常数据");
            buffer.Write(bytes, 0, read);
        }
        buffer.Position = 0;
    }

    private void LogFailure(string operation, Exception error, TimeSpan requestTimeout)
    {
        var reason = error is OperationCanceledException
            ? $"请求超过 {requestTimeout.TotalSeconds:0} 秒，已跳过"
            : error.Message;
        _log($"[网络] {operation}失败: {error.GetType().Name}: {reason}");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
        _adImages.Dispose();
    }
}
