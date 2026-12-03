using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShiKe.Services;

internal static class AdNetworkChecks
{
    private static readonly Uri Site = new("https://open.cancanneed.top");

    internal static void ReadsOptionalFieldsAndKeepsLegacyText()
    {
        const string body = """
            {"ads":[
              {"location":"top","type":"text","text":"旧文案","style":"font-style: italic"},
              {"location":"top","type":"text","text":"图片回退","imageUrl":"/ads/banner.png","imageAlt":"素材说明",
               "link":"https://example.com/promo","textStyle":{"fontFamily":"Microsoft YaHei UI","fontSize":16,
               "color":"#DB9047","bold":true,"italic":true,"underline":true}},
              {"location":"bottom","type":"text","text":"无效字段仍显示","imageUrl":"//example.com/bad.png",
               "textStyle":{"fontFamily":"https://example.com/#Bad","fontSize":400,"color":"bad",
               "bold":"yes","italic":true,"underline":false}}
            ]}
            """;
        using var service = new NetworkService(new StubHttpMessageHandler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") })), _ => { });
        var ads = service.FetchAdsAsync().GetAwaiter().GetResult();

        Require(ads.Count == 3 && ads[0].Text == "旧文案" && ads[0].Style == "font-style: italic" &&
                ads[0].ImageUrl is null && ads[0].TextStyle is null, "旧文字广告字段应继续可用");
        Require(ads[1].ImageUrl == new Uri(Site, "/ads/banner.png") && ads[1].Text == "图片回退" &&
                ads[1].ImageAlt == "素材说明" && ads[1].Link == "https://example.com/promo" &&
                ads[1].TextStyle == new AdTextStyle("Microsoft YaHei UI", 16, 0xDB9047, true, true, true), "新增字段应完整解析");
        Require(ads[2].Text == "无效字段仍显示" && ads[2].ImageUrl is null &&
                ads[2].TextStyle == new AdTextStyle(null, null, null, false, true, false), "坏字段应各自回退，保留其他样式与文字");
    }

    internal static void LoadsFrozenImagesAndRejectsInvalidSources()
    {
        var requests = new List<Uri>();
        using var service = new NetworkService(new StubHttpMessageHandler((_, _) => throw new InvalidOperationException("图片应走专用客户端")),
            _ => { }, new StubHttpMessageHandler((request, _) =>
            {
                requests.Add(request.RequestUri!);
                var response = request.RequestUri!.AbsolutePath switch
                {
                    "/banner.png" => Reply(Encode(new PngBitmapEncoder())),
                    "/banner.jpg" => Reply(Encode(new JpegBitmapEncoder())),
                    "/invalid.png" => Reply([0, 1, 2, 3, 4, 5, 6, 7]),
                    "/large.png" => Reply(new byte[NetworkService.MaxResponseBytes + 1]),
                    "/wide.png" => Reply(Encode(new PngBitmapEncoder(), 4097)),
                    "/redirect" => new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
                        { Headers = { Location = new Uri("https://example.com/redirect.png") } },
                    _ => throw new InvalidOperationException("不应请求此图片"),
                };
                return Task.FromResult(response);
            }));

        foreach (var file in new[] { "/banner.png", "/banner.jpg" })
        {
            var image = Task.Run(() => service.FetchAdImageAsync(new Uri(Site, file), CancellationToken.None)).GetAwaiter().GetResult();
            Require(image is { IsFrozen: true, PixelWidth: 12, PixelHeight: 4 }, "PNG 和 JPEG 应在流关闭后安全跨线程使用");
            image!.CopyPixels(new byte[12 * 4 * 4], 12 * 4, 0);
        }

        foreach (var url in new[] { new Uri(Site, "/invalid.png"), new Uri(Site, "/large.png"),
                     new Uri(Site, "/wide.png"), new Uri(Site, "/redirect"), new Uri("https://example.com/unrequested") })
            Require(service.FetchAdImageAsync(url, CancellationToken.None).GetAwaiter().GetResult() is null,
                "坏图、超限素材、重定向及第三方地址应回退到文字");
        Require(requests.Count == 6 && requests.All(uri => uri.Host == Site.Host), "图片请求仅发送到广告同站地址");

        static HttpResponseMessage Reply(byte[] data)
            => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
    }

    private static byte[] Encode(BitmapEncoder encoder, int width = 12)
    {
        const int height = 4;
        var stride = width * 3;
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, new byte[stride * height], stride);
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
