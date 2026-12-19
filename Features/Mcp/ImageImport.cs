using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using SjolystInnovation.AppKit.Mcp;
using SjolystInnovation.AppKit.Storage;
using SjolystInnovation.AppKit.Storage.Images;

namespace altinnendata_api.Features.Mcp
{
    /// <summary>Either the stored image or a short reason it was not stored. The reason is written for an AI assistant.</summary>
    public sealed record ImageImportResult(ContentImage? Image, string? Error);

    /// <summary>
    /// Downloads an image from a public https URL and stores it as a content image. The URL comes from an AI
    /// assistant, so it is untrusted. Only public addresses are reached, redirects are followed by hand, and the
    /// body is capped while it streams.
    /// </summary>
    public sealed partial class ImageImport(
        IHttpClientFactory httpClientFactory,
        IContentImageService images,
        IOptions<AppKitContentImagesOptions> imageOptions,
        ILogger<ImageImport> logger)
    {
        public const string HttpClientName = "ImageImport";
        public const int MaxBytes = 15 * 1024 * 1024;
        public const string UserAgent = "Altinnendata-ImageImport/1.0";

        /// <summary>The largest download in bytes: 15 MB, or the image store's own limit when that is lower.</summary>
        public long Limit => Math.Min(MaxBytes, imageOptions.Value.MaxImageBytes);
        public const int MaxRedirects = 2;
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

        /// <summary>Covers the whole fetch, including redirects and the body.</summary>
        public TimeSpan Timeout { get; set; } = DefaultTimeout;

        /// <summary>The primary handler for the named client: public addresses only, no redirects, no proxy.</summary>
        public static SocketsHttpHandler CreateHandler() => new()
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            MaxResponseHeadersLength = 16,
            ConnectTimeout = DefaultTimeout,
            ConnectCallback = AppKitSafeHttp.CreateConnectCallback(),
        };

        public async Task<ImageImportResult> FromUrlAsync(string url, string? userId, CancellationToken ct)
        {
            if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || !uri.IsAbsoluteUri || uri.UserInfo.Length > 0)
            {
                return Fail("The image URL is not valid.");
            }

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(Timeout);
                return await FetchAsync(uri, userId, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return Fail("The image took too long to download.");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                LogDownloadFailed(logger, ex, uri.Host);
                return Fail("The image could not be downloaded.");
            }
            catch (AppKitFileRefusedException ex)
            {
                return Fail(ex.Message.Contains("exceeds", StringComparison.OrdinalIgnoreCase) ? TooLarge() : "The file is not an image.");
            }
        }

        private async Task<ImageImportResult> FetchAsync(Uri start, string? userId, CancellationToken ct)
        {
            var http = httpClientFactory.CreateClient(HttpClientName);
            var current = start;

            for (var redirects = 0; ; redirects++)
            {
                var refusal = Check(current);
                if (refusal is not null)
                {
                    return Fail(refusal);
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                request.Headers.UserAgent.ParseAdd(UserAgent);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
                using var response = await http
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);

                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                    or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    if (response.Headers.Location is not { } location)
                    {
                        return Fail("The image could not be downloaded.");
                    }

                    if (redirects >= MaxRedirects)
                    {
                        return Fail("The image URL redirected too many times.");
                    }

                    current = new Uri(current, location);
                    continue;
                }

                if (response.StatusCode != HttpStatusCode.OK)
                {
                    return Fail("The image could not be downloaded.");
                }

                return await StoreAsync(response, current, userId, ct).ConfigureAwait(false);
            }
        }

        private async Task<ImageImportResult> StoreAsync(HttpResponseMessage response, Uri url, string? userId, CancellationToken ct)
        {
            var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                return Fail("The file is not an image.");
            }

            if (response.Content.Headers.ContentLength > Limit)
            {
                return Fail(TooLarge());
            }

            var body = await ReadCappedAsync(response.Content, Limit, ct).ConfigureAwait(false);
            if (body is null)
            {
                return Fail(TooLarge());
            }

            if (body.Length == 0)
            {
                return Fail("The file is not an image.");
            }

            using var stream = new MemoryStream(body);
            var image = await images.CreateAsync(stream, FileNameFrom(url), userId, ct).ConfigureAwait(false);
            return new ImageImportResult(image, null);
        }

        private string TooLarge()
        {
            var limit = Limit;
            var mb = 1024 * 1024;
            var size = limit % mb == 0 ? $"{limit / mb} MB"
                : limit >= mb ? $"{limit / (double)mb:0.#} MB"
                : $"{Math.Max(1, limit / 1024)} KB";
            return $"The image is larger than {size}.";
        }

        /// <summary>Returns why the URL may not be fetched, or null when it may. A host name is checked again when it connects.</summary>
        private static string? Check(Uri uri)
        {
            if (uri.Scheme != Uri.UriSchemeHttps)
            {
                return "The image URL must use https.";
            }

            var host = uri.Host.TrimStart('[').TrimEnd(']');
            if (IPAddress.TryParse(host, out var address) && !AppKitSafeHttp.IsPublicAddress(address))
            {
                return "The image URL must point to a public address.";
            }

            return null;
        }

        private static async Task<byte[]?> ReadCappedAsync(HttpContent content, long limit, CancellationToken ct)
        {
            var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                using var memory = new MemoryStream();
                var buffer = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    if (memory.Length + read > limit)
                    {
                        return null;
                    }

                    memory.Write(buffer, 0, read);
                }

                return memory.ToArray();
            }
        }

        /// <summary>The last path segment of the URL with anything unsafe replaced, or "image" when nothing is left.</summary>
        internal static string FileNameFrom(Uri url)
        {
            var segment = url.AbsolutePath.TrimEnd('/');
            segment = segment[(segment.LastIndexOf('/') + 1)..];
            try
            {
                segment = Uri.UnescapeDataString(segment);
            }
            catch (UriFormatException)
            {
                // Keep the raw segment.
            }

            segment = segment[(segment.LastIndexOfAny(['/', '\\']) + 1)..];
            var clean = UnsafeCharacters().Replace(segment, "_").Trim('.', '_');
            if (clean.Length > 100)
            {
                clean = clean[^100..];
            }

            return clean.Length == 0 ? "image" : clean;
        }

        [GeneratedRegex("[^A-Za-z0-9._-]")]
        private static partial Regex UnsafeCharacters();

        private static ImageImportResult Fail(string error) => new(null, error);

        [LoggerMessage(Level = LogLevel.Information, Message = "Image download from {Host} failed.")]
        private static partial void LogDownloadFailed(ILogger logger, Exception ex, string host);
    }
}
