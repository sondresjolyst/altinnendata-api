using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using SjolystInnovation.AppKit.Storage;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Features.Mcp;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>Image import from a public URL: https only, public addresses only, bounded redirects, size and type checks.</summary>
public class ImageImportTests : TestBase
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            return respond(request, ct);
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static HttpResponseMessage Image(byte[] bytes, string type = "image/png")
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static HttpResponseMessage Redirect(string to)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(to);
        return response;
    }

    private static (ImageImport Import, StubHandler Handler, ApplicationDbContext Db) Create(
        Func<HttpRequestMessage, HttpResponseMessage> respond, long limit = ImageImport.MaxBytes) =>
        Create((r, _) => Task.FromResult(respond(r)), limit);

    private static IOptions<AppKitContentImagesOptions> Limit(long bytes) =>
        Options.Create(new AppKitContentImagesOptions { MaxImageBytes = bytes });

    private static (ImageImport Import, StubHandler Handler, ApplicationDbContext Db) Create(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond, long limit = ImageImport.MaxBytes)
    {
        var db = CreateDbContext();
        var handler = new StubHandler(respond);
        return (new ImageImport(new StubFactory(handler), CreateImageService(db), Limit(limit), NullLogger<ImageImport>.Instance), handler, db);
    }

    [Fact]
    public async Task StoresAValidPng()
    {
        var (import, handler, db) = Create(_ => Image(Png));

        var result = await import.FromUrlAsync("https://example.com/pics/cat.png", "u1", TestContext.Current.CancellationToken);

        Assert.Null(result.Error);
        Assert.NotNull(result.Image);
        Assert.Single(db.ContentImages);
        Assert.Equal("cat.png", result.Image.FileName);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("http://example.com/a.png")]
    [InlineData("ftp://example.com/a.png")]
    [InlineData("file:///etc/passwd")]
    [InlineData("file:///relative/a.png")]
    public async Task RefusesANonHttpsUrl(string url)
    {
        var (import, handler, _) = Create(_ => Image(Png));

        var result = await import.FromUrlAsync(url, null, TestContext.Current.CancellationToken);

        Assert.Null(result.Image);
        Assert.Equal("The image URL must use https.", result.Error);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("relative/a.png")]
    [InlineData("https://user:pw@example.com/a.png")]
    [InlineData("https://user@example.com/a.png")]
    public async Task RefusesAnInvalidUrl(string url)
    {
        var (import, handler, _) = Create(_ => Image(Png));

        var result = await import.FromUrlAsync(url, null, TestContext.Current.CancellationToken);

        Assert.Null(result.Image);
        Assert.Equal("The image URL is not valid.", result.Error);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("https://127.0.0.1/a.png")]
    [InlineData("https://10.1.2.3/a.png")]
    [InlineData("https://192.168.0.1/a.png")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://[::1]/a.png")]
    [InlineData("https://[::ffff:10.0.0.1]/a.png")]
    [InlineData("https://2130706433/a.png")]
    public async Task RefusesAPrivateAddress(string url)
    {
        var (import, handler, _) = Create(_ => Image(Png));

        var result = await import.FromUrlAsync(url, null, TestContext.Current.CancellationToken);

        Assert.Null(result.Image);
        Assert.Equal("The image URL must point to a public address.", result.Error);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://[fd00::1]/a.png")]
    public async Task RefusesARedirectIntoAPrivateAddress(string target)
    {
        var (import, handler, db) = Create(r => r.RequestUri!.Host == "example.com" ? Redirect(target) : Image(Png));

        var result = await import.FromUrlAsync("https://example.com/a.png", null, TestContext.Current.CancellationToken);

        Assert.Null(result.Image);
        Assert.Equal("The image URL must point to a public address.", result.Error);
        Assert.Single(handler.Requests);
        Assert.Empty(db.ContentImages);
    }

    [Fact]
    public async Task RefusesARedirectToHttp()
    {
        var (import, handler, _) = Create(_ => Redirect("http://example.com/b.png"));

        var result = await import.FromUrlAsync("https://example.com/a.png", null, TestContext.Current.CancellationToken);

        Assert.Equal("The image URL must use https.", result.Error);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task FollowsTwoRedirectsAndRefusesAThird()
    {
        var hops = 0;
        var (import, handler, _) = Create(_ => hops++ < 2 ? Redirect($"https://example.com/{hops}.png") : Image(Png));
        Assert.Null((await import.FromUrlAsync("https://example.com/a.png", null, TestContext.Current.CancellationToken)).Error);
        Assert.Equal(3, handler.Requests.Count);

        var (looping, loopHandler, _) = Create(_ => Redirect("https://example.com/again.png"));
        var result = await looping.FromUrlAsync("https://example.com/a.png", null, TestContext.Current.CancellationToken);

        Assert.Null(result.Image);
        Assert.Equal("The image URL redirected too many times.", result.Error);
        Assert.Equal(3, loopHandler.Requests.Count);
    }

    [Fact]
    public async Task RefusesAContentTypeThatIsNotAnImage()
    {
        var (import, _, db) = Create(_ => Image("<html></html>"u8.ToArray(), "text/html"));

        var result = await import.FromUrlAsync("https://example.com/a.png", null, TestContext.Current.CancellationToken);

        Assert.Equal("The file is not an image.", result.Error);
        Assert.Empty(db.ContentImages);
    }

    [Fact]
    public async Task RefusesBytesThatAreNotAnImageEvenWithAnImageType()
    {
        var (import, _, db) = Create(_ => Image("this is plain text"u8.ToArray(), "image/png"));

        var result = await import.FromUrlAsync("https://example.com/a.png", null, TestContext.Current.CancellationToken);

        Assert.Null(result.Image);
        Assert.Equal("The file is not an image.", result.Error);
        Assert.Empty(db.ContentImages);
    }

    [Fact]
    public async Task RefusesAnOverSizeBodyWithoutAContentLength()
    {
        var big = new byte[ImageImport.MaxBytes + 1];
        var (import, _, db) = Create(_ =>
        {
            var content = new StreamContent(new MemoryStream(big));
            content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });

        var result = await import.FromUrlAsync("https://example.com/a.png", null, TestContext.Current.CancellationToken);

        Assert.Equal("The image is larger than 15 MB.", result.Error);
        Assert.Empty(db.ContentImages);
    }

    [Fact]
    public async Task RefusesAnOverSizeContentLengthWithoutReadingTheBody()
    {
        var read = false;
        var (import, _, _) = Create(_ =>
        {
            var content = new StreamContent(new CountingStream(() => read = true));
            content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            content.Headers.ContentLength = ImageImport.MaxBytes + 1;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });

        var result = await import.FromUrlAsync("https://example.com/a.png", null, TestContext.Current.CancellationToken);

        Assert.Equal("The image is larger than 15 MB.", result.Error);
        Assert.False(read);
    }

    [Fact]
    public async Task UsesTheStoresLowerLimitAndNamesIt()
    {
        var (streamed, _, _) = Create(_ => Image(new byte[3 * 1024 * 1024 + 1]), limit: 3 * 1024 * 1024);
        Assert.Equal("The image is larger than 3 MB.", (await streamed.FromUrlAsync("https://example.com/a.png", null, TestContext.Current.CancellationToken)).Error);

        var read = false;
        var (declared, _, _) = Create(_ =>
        {
            var content = new StreamContent(new CountingStream(() => read = true));
            content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            content.Headers.ContentLength = 2 * 1024 * 1024 + 1;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }, limit: 2 * 1024 * 1024);
        Assert.Equal("The image is larger than 2 MB.", (await declared.FromUrlAsync("https://example.com/a.png", null, TestContext.Current.CancellationToken)).Error);
        Assert.False(read);
    }

    [Fact]
    public async Task TheStoresDefaultLimitIsNotExceeded()
    {
        var (import, _, db) = Create(_ => Image(new byte[5 * 1024 * 1024 + 1]), limit: new AppKitContentImagesOptions().MaxImageBytes);

        var result = await import.FromUrlAsync("https://example.com/a.png", null, TestContext.Current.CancellationToken);

        Assert.Equal("The image is larger than 5 MB.", result.Error);
        Assert.Empty(db.ContentImages);
    }

    [Fact]
    public async Task ASizeRefusalFromTheStoreIsNotReportedAsNotAnImage()
    {
        var images = new Mock<IContentImageService>();
        images.Setup(i => i.CreateAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AppKitFileRefusedException("The file exceeds the 5 MB limit."));
        var handler = new StubHandler((_, _) => Task.FromResult(Image(Png)));
        var import = new ImageImport(new StubFactory(handler), images.Object, Limit(ImageImport.MaxBytes), NullLogger<ImageImport>.Instance);

        var result = await import.FromUrlAsync("https://example.com/a.png", null, TestContext.Current.CancellationToken);

        Assert.Equal("The image is larger than 15 MB.", result.Error);
    }

    [Fact]
    public async Task SendsAUserAgent()
    {
        var (import, handler, _) = Create(r =>
        {
            Assert.Equal("Altinnendata-ImageImport/1.0", r.Headers.UserAgent.ToString());
            return Image(Png);
        });

        Assert.Null((await import.FromUrlAsync("https://example.com/a.png", null, TestContext.Current.CancellationToken)).Error);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task AnErrorStatusIsADownloadFailure()
    {
        var (import, _, _) = Create(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var result = await import.FromUrlAsync("https://example.com/a.png", null, TestContext.Current.CancellationToken);

        Assert.Equal("The image could not be downloaded.", result.Error);
    }

    [Fact]
    public async Task ANetworkFailureIsADownloadFailure()
    {
        var (import, _, _) = Create((_, _) => throw new HttpRequestException("boom"));

        var result = await import.FromUrlAsync("https://example.com/a.png", null, TestContext.Current.CancellationToken);

        Assert.Equal("The image could not be downloaded.", result.Error);
    }

    [Fact]
    public async Task ASlowServerTimesOut()
    {
        var (import, _, _) = Create(async (_, ct) =>
        {
            await Task.Delay(System.Threading.Timeout.Infinite, ct);
            return new HttpResponseMessage();
        });
        import.Timeout = TimeSpan.FromMilliseconds(100);

        var result = await import.FromUrlAsync("https://example.com/a.png", null, TestContext.Current.CancellationToken);

        Assert.Equal("The image took too long to download.", result.Error);
    }

    [Fact]
    public async Task ACancelledCallerIsNotSwallowed()
    {
        var (import, _, _) = Create(async (_, ct) =>
        {
            await Task.Delay(System.Threading.Timeout.Infinite, ct);
            return new HttpResponseMessage();
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => import.FromUrlAsync("https://example.com/a.png", null, cts.Token));
    }

    [Theory]
    [InlineData("https://example.com/", "image")]
    [InlineData("https://example.com/a/b/cat%20photo.png", "cat_photo.png")]
    [InlineData("https://example.com/a/..%2F..%2Fetc%2Fpasswd", "passwd")]
    [InlineData("https://example.com/a/%3Cx%3E.png", "x_.png")]
    public void SanitizesTheFileName(string url, string expected) =>
        Assert.Equal(expected, ImageImport.FileNameFrom(new Uri(url)));

    [Fact]
    public async Task TheRealHandlerNeverConnectsToALoopbackAddress()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var services = new ServiceCollection();
            services.AddHttpClient(ImageImport.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(ImageImport.CreateHandler);
            using var provider = services.BuildServiceProvider();
            var db = CreateDbContext();
            var import = new ImageImport(
                provider.GetRequiredService<IHttpClientFactory>(), CreateImageService(db), Limit(ImageImport.MaxBytes), NullLogger<ImageImport>.Instance);

            var result = await import.FromUrlAsync($"https://localhost:{port}/a.png", null, TestContext.Current.CancellationToken);

            Assert.Null(result.Image);
            Assert.Equal("The image could not be downloaded.", result.Error);
            Assert.False(listener.Pending());
        }
        finally
        {
            listener.Stop();
        }
    }

    private sealed class CountingStream(Action onRead) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) { onRead(); return 0; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { onRead(); return ValueTask.FromResult(0); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
