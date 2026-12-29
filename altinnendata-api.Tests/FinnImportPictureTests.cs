using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using altinnendata_api.Features.Finn;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The advert import stores the pictures the image library accepts and skips the ones it refuses.</summary>
public class FinnImportPictureTests : TestBase
{
    private const string AdUrl = "https://www.finn.no/recommerce/forsale/item/123456789";

    private static string Photo(string name) =>
        $"https://images.finncdn.no/dynamic/1280w/2026/1/vertical-0/01/1/123/456/789_{name}.jpg";

    private static readonly byte[] Avif =
        [0, 0, 0, 0x1C, .. "ftypavif"u8, 0, 0, 0, 0, .. "avifmif1miaf"u8, 0, 0, 0, 0];

    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap)) canvas.Clear(new SKColor(40, 90, 160));
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 85);
        return data.ToArray();
    }

    /// <summary>Answers the advert page and each picture from a fixed table, as finn.no and its image host would.</summary>
    private sealed class FinnStub(Dictionary<string, (byte[] Body, string Type)> pages) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (!pages.TryGetValue(request.RequestUri!.ToString(), out var page))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });

            var content = new ByteArrayContent(page.Body);
            content.Headers.ContentType = new MediaTypeHeaderValue(page.Type);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content, RequestMessage = request });
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    [Fact]
    public async Task SkipsAPictureTheLibraryRefusesAndStillImportsTheAd()
    {
        var html = $"""
            <html><head>
            <meta property="og:title" content="Gaming-PC med RTX 5070" />
            <meta property="og:image" content="{Photo("front")}" />
            </head><body>
            <img src="{Photo("front")}" />
            <img src="{Photo("inside")}" />
            </body></html>
            """;
        var handler = new FinnStub(new()
        {
            [AdUrl] = (System.Text.Encoding.UTF8.GetBytes(html), "text/html"),
            [Photo("front")] = (Jpeg(640, 480), "image/jpeg"),
            [Photo("inside")] = (Avif, "image/avif"),
        });
        await using var db = CreateDbContext();

        var result = await ImportFinnAd.Handle(
            new FinnImportRequest(AdUrl),
            new StubFactory(handler),
            CreateImageService(db),
            MakeControllerContext(isAdmin: true).HttpContext,
            NullLoggerFactory.Instance,
            TestContext.Current.CancellationToken);

        var ad = Assert.IsType<Ok<FinnImportResponse>>(result).Value!;
        Assert.Equal("Gaming-PC med RTX 5070", ad.Title);
        var stored = Assert.Single(db.ContentImages);
        Assert.Equal([stored.Id], ad.ImageIds);
        Assert.Equal(stored.Id, ad.CoverImageId);
        Assert.Equal("789_front.jpg", stored.FileName);
        Assert.Equal(1, ad.SkippedImages);
    }
}
