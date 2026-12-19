using System.ComponentModel;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using SjolystInnovation.AppKit.Mcp;
using altinnendata_api.Constants;
using altinnendata_api.Features.Articles;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Faq;
using altinnendata_api.Helpers;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Mcp
{
    /// <summary>
    /// Write tools for an AI assistant. They create drafts and change drafts, nothing else. Every write goes through
    /// the article and FAQ services with an MCP change source, so it lands unpublished and is recorded in the history.
    /// A published item is refused. The owner reviews and publishes in admin.
    /// </summary>
    public sealed partial class ContentWriteTools(
        ArticleService articles,
        FaqService faqs,
        ImageImport images,
        ContentVersionService versions,
        McpCaller caller,
        ApplicationDbContext db,
        IConfiguration config,
        ILogger<ContentWriteTools> logger)
    {
        private const string English = "en";
        private const string DefaultAnchor = "sporsmal";

        private const string MarkdownHelp =
            "Markdown. Each \"## heading\" starts a new text block. A line with only an image, \"![alt text](https://...)\", becomes an image block: the image is downloaded and stored, and alt text is required. Other markdown stays as it is inside a text block.";

        [McpServerTool(Name = "create_article_draft", Title = "Create an article draft", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
        [Description("Creates a new article as an unpublished draft. Drafts are never published by this tool: the site owner reviews and publishes them in admin. Returns the id, the slug, the admin link and any images that could not be added (their lines are kept as text).")]
        [Authorize(Policy = AppKitMcpPolicies.Write)]
        public async Task<CallToolResult> CreateArticleDraft(
            RequestContext<CallToolRequestParams> request,
            [Description("Norwegian title, at most 200 characters.")] string title,
            [Description("Norwegian summary for the article list, at most 300 characters.")] string summary,
            [Description("Norwegian body. " + MarkdownHelp)] string markdown,
            [Description("Optional slug for the address. Made from the title when left out.")] string? slug = null,
            [Description("Optional English title. Needed when summaryEn or markdownEn is given.")] string? titleEn = null,
            [Description("Optional English summary.")] string? summaryEn = null,
            [Description("Optional English body, in the same markdown format.")] string? markdownEn = null,
            [Description("Optional https URL of a cover image to download and store.")] string? coverImageUrl = null,
            [Description("Optional alt text for the cover. Not stored: the site describes the cover with the article title.")] string? coverAlt = null,
            CancellationToken ct = default)
        {
            if (EnglishMissingTitle(titleEn, summaryEn, markdownEn) is { } englishError) return englishError;

            var source = await caller.SourceAsync(request.User, ct);
            var state = new ImageState(source.UserId);

            var (translations, blocks) = await TranslationsAsync(title, summary, markdown, titleEn, summaryEn, markdownEn, null, state, ct);
            var cover = await CoverAsync(coverImageUrl, null, state, ct);

            var result = await articles.CreateAsync(new ArticleInput(slug, false, cover, translations), source, ct);
            if (!result.Succeeded)
            {
                await versions.CleanUpImagesAsync(ContentEntityTypes.Article, 0, state.Imported);
                return ToolErrors.From(result, "The article could not be created.", blocks);
            }

            var article = result.Value!;
            return ToolResults.Ok(new
            {
                article.Id,
                article.Slug,
                AdminUrl = McpLinks.AdminArticle(config, article.Id),
                ImageFailures = state.Failures,
            });
        }

        [McpServerTool(Name = "update_article_draft", Title = "Update an article draft", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
        [Description("Replaces the title, summary and body of an unpublished article draft. A published article is refused: the owner must unpublish it in admin first. The draft is never published by this tool. When every English field is left out, the English translation is kept as it is. When coverImageUrl is left out, the cover is kept. Images already on the site, as get_article gives them, are reused without a new download.")]
        [Authorize(Policy = AppKitMcpPolicies.Write)]
        public async Task<CallToolResult> UpdateArticleDraft(
            RequestContext<CallToolRequestParams> request,
            [Description("The article id.")] int id,
            [Description("Norwegian title, at most 200 characters.")] string title,
            [Description("Norwegian summary for the article list, at most 300 characters.")] string summary,
            [Description("Norwegian body. " + MarkdownHelp)] string markdown,
            [Description("Optional English title. Needed when summaryEn or markdownEn is given.")] string? titleEn = null,
            [Description("Optional English summary.")] string? summaryEn = null,
            [Description("Optional English body, in the same markdown format.")] string? markdownEn = null,
            [Description("Optional https URL of a new cover image. Left out keeps the current cover.")] string? coverImageUrl = null,
            [Description("Optional alt text for the cover. Not stored: the site describes the cover with the article title.")] string? coverAlt = null,
            CancellationToken ct = default)
        {
            if (EnglishMissingTitle(titleEn, summaryEn, markdownEn) is { } englishError) return englishError;

            var current = await ArticleQueries.FindForEditAsync(id, db, ct);
            if (current == null) return ToolResults.Error($"No article with id {id}.");
            var existing = ArticleMapping.ToAdmin(current);
            var keepEnglish = titleEn == null ? existing.Translations.FirstOrDefault(t => t.Locale == English) : null;

            var source = await caller.SourceAsync(request.User, ct);
            var state = new ImageState(source.UserId);

            var (translations, blocks) = await TranslationsAsync(title, summary, markdown, titleEn, summaryEn, markdownEn, keepEnglish, state, ct);
            var cover = await CoverAsync(coverImageUrl, existing.CoverImageId, state, ct);

            var result = await articles.UpdateAsync(id, new ArticleInput(null, false, cover, translations), source, requireUnpublished: true, ct);
            if (!result.Succeeded)
            {
                await versions.CleanUpImagesAsync(ContentEntityTypes.Article, id, state.Imported);
                return ToolErrors.From(result, $"No article with id {id}.", blocks);
            }

            var article = result.Value!;
            return ToolResults.Ok(new
            {
                article.Id,
                article.Slug,
                AdminUrl = McpLinks.AdminArticle(config, article.Id),
                ImageFailures = state.Failures,
            });
        }

        [McpServerTool(Name = "create_faq_item", Title = "Create a FAQ item", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
        [Description("Creates a new FAQ item as an unpublished draft at the end of the list. It is never published by this tool: the site owner reviews and publishes it in admin. Returns the id, the anchor and the admin link.")]
        [Authorize(Policy = AppKitMcpPolicies.Write)]
        public async Task<CallToolResult> CreateFaqItem(
            RequestContext<CallToolRequestParams> request,
            [Description("Norwegian question, at most 200 characters.")] string question,
            [Description("Norwegian answer as plain text, at most 4000 characters.")] string answer,
            [Description("Optional anchor for links to the question, such as \"frakt\". Made from the question when left out.")] string? anchor = null,
            [Description("Optional English question. Give it together with answerEn.")] string? questionEn = null,
            [Description("Optional English answer. Give it together with questionEn.")] string? answerEn = null,
            CancellationToken ct = default)
        {
            if (EnglishPair(questionEn, answerEn) is { } englishError) return englishError;

            var source = await caller.SourceAsync(request.User, ct);
            var chosen = string.IsNullOrWhiteSpace(anchor) ? await FreeAnchorAsync(question, ct) : Slugify.Create(anchor);
            var translations = FaqTranslations(question, answer, questionEn, answerEn, null);

            var result = await faqs.CreateAsync(new FaqInput(chosen, false, translations), source, ct);
            if (!result.Succeeded) return ToolErrors.From(result, "The FAQ item could not be created.", FaqBlocks(translations));

            var item = result.Value!;
            return ToolResults.Ok(new { item.Id, item.Anchor, AdminUrl = McpLinks.AdminFaq(config, item.Id) });
        }

        [McpServerTool(Name = "update_faq_item", Title = "Update a FAQ item", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
        [Description("Replaces the question and answer of an unpublished FAQ item. A published item is refused: the owner must unpublish it in admin first. The item is never published by this tool. A left out anchor keeps the current one, and left out English fields keep the English translation.")]
        [Authorize(Policy = AppKitMcpPolicies.Write)]
        public async Task<CallToolResult> UpdateFaqItem(
            RequestContext<CallToolRequestParams> request,
            [Description("The FAQ item id.")] int id,
            [Description("Norwegian question, at most 200 characters.")] string question,
            [Description("Norwegian answer as plain text, at most 4000 characters.")] string answer,
            [Description("Optional new anchor. Left out keeps the current anchor.")] string? anchor = null,
            [Description("Optional English question. Give it together with answerEn.")] string? questionEn = null,
            [Description("Optional English answer. Give it together with questionEn.")] string? answerEn = null,
            CancellationToken ct = default)
        {
            if (EnglishPair(questionEn, answerEn) is { } englishError) return englishError;

            var current = await FaqQueries.FindAdminAsync(id, db, ct);
            if (current == null) return ToolResults.Error($"No FAQ item with id {id}.");

            var source = await caller.SourceAsync(request.User, ct);
            var chosen = string.IsNullOrWhiteSpace(anchor) ? current.Anchor : Slugify.Create(anchor);
            var keepEnglish = questionEn == null ? current.Translations.FirstOrDefault(t => t.Locale == English) : null;
            var translations = FaqTranslations(question, answer, questionEn, answerEn, keepEnglish);

            var result = await faqs.UpdateAsync(id, new FaqInput(chosen, false, translations), source, requireUnpublished: true, ct);
            if (!result.Succeeded) return ToolErrors.From(result, $"No FAQ item with id {id}.", FaqBlocks(translations));

            var item = result.Value!;
            return ToolResults.Ok(new { item.Id, item.Anchor, AdminUrl = McpLinks.AdminFaq(config, item.Id) });
        }

        private static CallToolResult? EnglishMissingTitle(string? titleEn, string? summaryEn, string? markdownEn) =>
            titleEn == null && (summaryEn != null || markdownEn != null)
                ? ToolResults.Error("titleEn is required when summaryEn or markdownEn is given.")
                : null;

        private static CallToolResult? EnglishPair(string? questionEn, string? answerEn) =>
            (questionEn == null) != (answerEn == null)
                ? ToolResults.Error("Give questionEn and answerEn together, or leave both out.")
                : null;

        private static List<FaqTranslationInput> FaqTranslations(
            string question, string answer, string? questionEn, string? answerEn, FaqTranslationDto? keepEnglish)
        {
            var list = new List<FaqTranslationInput> { new(Locales.Default, question, answer) };
            if (questionEn != null && answerEn != null) list.Add(new(English, questionEn, answerEn));
            else if (keepEnglish != null) list.Add(new(English, keepEnglish.Question, keepEnglish.Answer));
            return list;
        }

        private static List<LocaleBlocks> FaqBlocks(List<FaqTranslationInput> translations) =>
            translations.Select(t => new LocaleBlocks(t.Locale, [])).ToList();

        /// <summary>An anchor made from the question that no item uses yet.</summary>
        private async Task<string> FreeAnchorAsync(string question, CancellationToken ct)
        {
            var baseAnchor = Slugify.Create(question ?? "");
            if (baseAnchor.Length > FaqInputValidator.MaxAnchor - 4) baseAnchor = baseAnchor[..(FaqInputValidator.MaxAnchor - 4)].TrimEnd('-');
            if (baseAnchor.Length == 0) baseAnchor = DefaultAnchor;

            var taken = (await db.FaqItems.AsNoTracking()
                    .Where(f => f.Anchor == baseAnchor || f.Anchor.StartsWith(baseAnchor + "-"))
                    .Select(f => f.Anchor)
                    .ToListAsync(ct))
                .Concat(FaqInputValidator.ReservedAnchors)
                .ToHashSet(StringComparer.Ordinal);

            var candidate = baseAnchor;
            for (var n = 2; taken.Contains(candidate); n++) candidate = $"{baseAnchor}-{n}";
            return candidate;
        }

        /// <summary>The Norwegian and, when given or kept, the English translation, with the blocks of each.</summary>
        private async Task<(List<ArticleTranslationInput>, List<LocaleBlocks>)> TranslationsAsync(
            string title, string summary, string markdown, string? titleEn, string? summaryEn, string? markdownEn,
            ArticleTranslationDto? keepEnglish, ImageState state, CancellationToken ct)
        {
            var translations = new List<ArticleTranslationInput>();
            var blocks = new List<LocaleBlocks>();

            var (no, noKinds) = await SectionsAsync(markdown, state, ct);
            translations.Add(new(Locales.Default, title ?? "", summary ?? "", no));
            blocks.Add(new(Locales.Default, noKinds));

            if (titleEn != null)
            {
                var (en, enKinds) = await SectionsAsync(markdownEn, state, ct);
                translations.Add(new(English, titleEn, summaryEn ?? "", en));
                blocks.Add(new(English, enKinds));
            }
            else if (keepEnglish != null)
            {
                translations.Add(new(English, keepEnglish.Title, keepEnglish.Summary, keepEnglish.Sections));
                blocks.Add(new(English, Kinds(keepEnglish.Sections)));
            }

            return (translations, blocks);
        }

        private static List<string> Kinds(JsonElement sections) =>
            sections.ValueKind != JsonValueKind.Array
                ? []
                : sections.EnumerateArray()
                    .Select(s => s.ValueKind == JsonValueKind.Object && s.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "")
                    .ToList();

        /// <summary>
        /// The editor's sections for <paramref name="markdown"/>. An image that cannot be added is listed in the
        /// failures and its line stays in the text around it.
        /// </summary>
        private async Task<(JsonElement, List<string>)> SectionsAsync(string? markdown, ImageState state, CancellationToken ct)
        {
            var sections = new List<Dictionary<string, object?>>();
            Dictionary<string, object?>? open = null;

            void AppendText(string text)
            {
                if (open == null)
                {
                    open = TextSection(null, text);
                    sections.Add(open);
                    return;
                }
                var body = (string)open["body"]!;
                open["body"] = body.Length == 0 ? text : body + "\n\n" + text;
            }

            foreach (var block in ArticleMarkdown.Split(markdown ?? "").Blocks)
            {
                switch (block)
                {
                    case TextBlock { Heading: null } text when open != null:
                        AppendText(text.Body);
                        break;
                    case TextBlock text:
                        open = TextSection(text.Heading, text.Body);
                        sections.Add(open);
                        break;
                    case ImageBlock image:
                        var line = $"![{image.Alt}]({image.Url})";
                        string? imageId = null;
                        if (string.IsNullOrWhiteSpace(image.Alt))
                        {
                            state.Failures.Add($"{image.Url}: missing alt text. Write it as ![description](url). The line is kept as text.");
                        }
                        else
                        {
                            var (id, error) = await state.ResolveAsync(this, image.Url, ct);
                            if (id == null) state.Failures.Add($"{image.Url}: {error} The line is kept as text.");
                            imageId = id;
                        }

                        if (imageId == null)
                        {
                            AppendText(line);
                        }
                        else
                        {
                            sections.Add(new Dictionary<string, object?>
                            {
                                ["id"] = NewId(), ["type"] = "image", ["visible"] = true,
                                ["imageId"] = imageId, ["alt"] = image.Alt.Trim(), ["layout"] = "standard",
                            });
                            open = null;
                        }
                        break;
                }
            }

            return (JsonSerializer.SerializeToElement(sections), sections.Select(s => (string)s["type"]!).ToList());
        }

        private static Dictionary<string, object?> TextSection(string? heading, string body) => new()
        {
            ["id"] = NewId(), ["type"] = "text", ["visible"] = true, ["heading"] = heading, ["body"] = body,
        };

        private static string NewId() => Guid.NewGuid().ToString("N");

        /// <summary>The cover image id: the new one from <paramref name="url"/>, else <paramref name="keep"/>.</summary>
        private async Task<string?> CoverAsync(string? url, string? keep, ImageState state, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(url)) return keep;
            var (id, error) = await state.ResolveAsync(this, url, ct);
            if (id != null) return id;
            state.Failures.Add($"Cover image {url}: {error} {(keep == null ? "The article has no cover image." : "The current cover is kept.")}");
            return keep;
        }

        /// <summary>The images of one tool call: each URL is fetched once, and new images are tracked for cleanup.</summary>
        private sealed class ImageState(string? userId)
        {
            private readonly Dictionary<string, (string? Id, string? Error)> _resolved = new(StringComparer.Ordinal);

            public List<string> Failures { get; } = [];
            public List<string> Imported { get; } = [];

            public async Task<(string? Id, string? Error)> ResolveAsync(ContentWriteTools tools, string url, CancellationToken ct)
            {
                url = url.Trim();
                if (_resolved.TryGetValue(url, out var known)) return known;
                var result = await tools.ResolveAsync(url, userId, ct);
                if (result.Id != null && result.Imported) Imported.Add(result.Id);
                _resolved[url] = (result.Id, result.Error);
                return (result.Id, result.Error);
            }
        }

        /// <summary>
        /// An image already on this site, as get_article links it, is reused. Any other URL is downloaded and stored.
        /// A storage or database failure is reported as a failed image, so the draft is still saved.
        /// </summary>
        private async Task<(string? Id, string? Error, bool Imported)> ResolveAsync(string url, string? userId, CancellationToken ct)
        {
            var own = McpLinks.ImageBase(config);
            if (url.StartsWith(own, StringComparison.OrdinalIgnoreCase))
            {
                var id = Uri.UnescapeDataString(url[own.Length..].Split('?', '#')[0]);
                return id.Length > 0 && await db.ContentImages.AnyAsync(i => i.Id == id, ct)
                    ? (id, null, false)
                    : (null, "That image is not on this site any more.", false);
            }

            try
            {
                var result = await images.FromUrlAsync(url, userId, ct);
                return result.Image != null ? (result.Image.Id, null, true) : (null, result.Error, false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                db.ChangeTracker.Clear();
                LogStoreFailed(logger, ex);
                return (null, "The image could not be stored.", false);
            }
        }

        [LoggerMessage(Level = LogLevel.Error, Message = "An MCP image import failed while storing the image")]
        private static partial void LogStoreFailed(ILogger logger, Exception exception);
    }
}
