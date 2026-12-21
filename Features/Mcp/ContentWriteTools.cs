using System.ComponentModel;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using SjolystInnovation.AppKit.Mcp;
using altinnendata_api.Constants;
using altinnendata_api.Features.Articles;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Faq;
using altinnendata_api.Features.Suggestions;
using altinnendata_api.Helpers;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Mcp
{
    /// <summary>
    /// Write tools for an AI assistant. They create drafts and change drafts. Every write goes through the article and
    /// FAQ services with an MCP change source, so it lands unpublished and is recorded in the history. A published item
    /// is refused, and a change to it is stored as a suggestion instead (SuggestionWriteTools.cs). The owner reviews and
    /// publishes in admin.
    /// An update merges with the item as it is inside the save, after the row lock, so an admin change committed in
    /// the meantime is kept. Hidden blocks are opaque to the assistant: get_article shows a placeholder line in their
    /// place, and an update puts each hidden block back unchanged, so the assistant can never read, change, remove or
    /// unhide one.
    /// </summary>
    public sealed partial class ContentWriteTools(
        ArticleService articles,
        FaqService faqs,
        ImageImport images,
        ContentVersionService versions,
        McpCaller caller,
        ApplicationDbContext db,
        IConfiguration config,
        SuggestionService suggestions,
        IValidator<ArticleInput> articleValidator,
        IValidator<FaqInput> faqValidator,
        ILogger<ContentWriteTools> logger)
    {
        /// <summary>The most images one call downloads. Images already on the site do not count.</summary>
        public const int MaxDownloads = 20;

        private const string English = "en";
        private const string DefaultAnchor = "sporsmal";

        private const string MarkdownHelp =
            "Markdown. Each \"## heading\" starts a new text block. A line with only an image, \"![alt text](https://...)\", becomes an image block: the image is downloaded and stored, and alt text is required. At most 50 blocks and 20 new images. Other markdown stays as it is inside a text block.";

        private const string HiddenHelp =
            " Hidden blocks are shown as \"<!-- hidden block N -->\" lines. Keep them where they are. You cannot see or change hidden blocks. The owner edits them in admin. Lines \"<!-- block -->\" separate blocks.";

        [McpServerTool(Name = "create_article_draft", Title = "Create an article draft", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
        [Description("Creates a new article as an unpublished draft. Drafts are never published by this tool: the site owner reviews and publishes them in admin. Returns the id, the slug, the admin link and any images that could not be added (their lines are left out).")]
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
            CancellationToken ct = default)
        {
            if (EnglishMissingTitle(titleEn, summaryEn, markdownEn) is { } englishError) return englishError;
            var draft = new Draft(title, summary, Blocks(markdown), titleEn, summaryEn, titleEn == null ? null : Blocks(markdownEn));
            if (TooManyBlocks(draft) is { } tooMany) return tooMany;

            var source = await caller.SourceAsync(request.User, ct);
            var state = new ImageState(source.UserId);
            try
            {
                await ResolveImagesAsync(draft, coverImageUrl, state, "The article has no cover image.", ct);
                var built = Build(draft, state, null, slug, state.Cover(coverImageUrl));

                var result = await articles.CreateAsync(built.Input, source, ct);
                if (!result.Succeeded)
                {
                    await CleanUpAsync(state, 0);
                    return ToolErrors.From(result, "The article could not be created.", built.Blocks);
                }

                return ArticleResult(result.Value!, state, built);
            }
            catch
            {
                await CleanUpAsync(state, 0);
                throw;
            }
        }

        [McpServerTool(Name = "update_article_draft", Title = "Update an article draft", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
        [Description("Replaces the title, summary and body of an unpublished article draft. A published article is refused: the owner must unpublish it in admin first. The draft is never published by this tool. When every English field is left out, the English translation is kept as it is. When coverImageUrl is left out, the cover is kept. Images already on the site, as get_article gives them, are reused with their caption and layout. A hidden block whose line is left out is kept at the end, and keptHiddenBlocks lists it." + HiddenHelp)]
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
            CancellationToken ct = default)
        {
            if (EnglishMissingTitle(titleEn, summaryEn, markdownEn) is { } englishError) return englishError;
            var draft = new Draft(title, summary, Blocks(markdown), titleEn, summaryEn, titleEn == null ? null : Blocks(markdownEn));
            if (TooManyBlocks(draft) is { } tooMany) return tooMany;

            // A cheap early answer, so a published article costs no downloads. The service checks again under the lock.
            var published = await db.Articles.AsNoTracking().Where(a => a.Id == id).Select(a => (bool?)a.Published).FirstOrDefaultAsync(ct);
            if (published == null) return ToolResults.Error($"No article with id {id}.");
            if (published == true) return ToolResults.Error(ServiceResult.PublishedMessage);

            var source = await caller.SourceAsync(request.User, ct);
            var state = new ImageState(source.UserId);
            try
            {
                await ResolveImagesAsync(draft, coverImageUrl, state, "The cover was not changed.", ct);

                Built? built = null;
                var result = await articles.UpdateAsync(id, article =>
                {
                    built = Build(draft, state, article, null, state.Cover(coverImageUrl) ?? article.CoverImageId);
                    return built.Input;
                }, source, requireUnpublished: true, ct);

                if (!result.Succeeded)
                {
                    await CleanUpAsync(state, id);
                    return ToolErrors.From(result, $"No article with id {id}.", built?.Blocks ?? []);
                }

                return ArticleResult(result.Value!, state, built);
            }
            catch
            {
                await CleanUpAsync(state, id);
                throw;
            }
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

            var source = await caller.SourceAsync(request.User, ct);
            IReadOnlyList<LocaleBlocks> blocks = [];
            var result = await faqs.UpdateAsync(id, item =>
            {
                var keepEnglish = questionEn == null ? item.Translations.FirstOrDefault(t => t.Locale == English) : null;
                var translations = FaqTranslations(question, answer, questionEn, answerEn,
                    keepEnglish == null ? null : new FaqTranslationDto(keepEnglish.Locale, keepEnglish.Question, keepEnglish.Answer));
                blocks = FaqBlocks(translations);
                return new FaqInput(string.IsNullOrWhiteSpace(anchor) ? item.Anchor : Slugify.Create(anchor), false, translations);
            }, source, requireUnpublished: true, ct);

            if (!result.Succeeded) return ToolErrors.From(result, $"No FAQ item with id {id}.", blocks);

            var saved = result.Value!;
            return ToolResults.Ok(new { saved.Id, saved.Anchor, AdminUrl = McpLinks.AdminFaq(config, saved.Id) });
        }

        private CallToolResult ArticleResult(ArticleAdminDto article, ImageState state, Built? built) => ToolResults.Ok(new
        {
            article.Id,
            article.Slug,
            AdminUrl = McpLinks.AdminArticle(config, article.Id),
            ImageFailures = state.Failures,
            KeptHiddenBlocks = built?.KeptHidden ?? [],
            IgnoredPlaceholders = built?.Ignored ?? [],
            KeptHiddenBlocksEn = built?.KeptHiddenEn ?? [],
            IgnoredPlaceholdersEn = built?.IgnoredEn ?? [],
        });

        /// <summary>Removes the images this call stored, when the save did not happen. Never throws.</summary>
        private async Task CleanUpAsync(ImageState state, int articleId)
        {
            if (state.Imported.Count == 0) return;
            db.ChangeTracker.Clear();
            await versions.CleanUpImagesAsync(ContentEntityTypes.Article, articleId, state.Imported);
        }

        /// <summary>The blocks of the markdown. Only an image this site serves may stay inside text, so an article never shows an outside or non-https image.</summary>
        private IReadOnlyList<MarkdownBlock> Blocks(string? markdown) =>
            ArticleMarkdown.Split(markdown ?? "", url => OwnImageId(url.Trim()) != null).Blocks;

        /// <summary>The parsed tool arguments of an article write.</summary>
        private sealed record Draft(
            string Title, string Summary, IReadOnlyList<MarkdownBlock> No,
            string? TitleEn, string? SummaryEn, IReadOnlyList<MarkdownBlock>? En);

        /// <summary>Refuses a body with more blocks than the editor allows, before anything is downloaded.</summary>
        private static CallToolResult? TooManyBlocks(Draft draft)
        {
            var errors = new Dictionary<string, string[]>();
            var blocks = new List<LocaleBlocks> { new(Locales.Default, []) };
            if (draft.No.Count > ArticleSections.MaxSections)
                errors[$"Translations[0].{ArticleSections.RootPath}"] = [$"sections must have at most {ArticleSections.MaxSections} items"];
            if (draft.En != null)
            {
                blocks.Add(new(English, []));
                if (draft.En.Count > ArticleSections.MaxSections)
                    errors[$"Translations[1].{ArticleSections.RootPath}"] = [$"sections must have at most {ArticleSections.MaxSections} items"];
            }
            return errors.Count == 0 ? null : ToolErrors.Invalid(errors, blocks);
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

        /// <summary>Downloads or finds every image of the call once, and records each image that cannot be added.</summary>
        private async Task ResolveImagesAsync(Draft draft, string? coverUrl, ImageState state, string coverKept, CancellationToken ct)
        {
            foreach (var url in draft.No.Concat(draft.En ?? []).OfType<TextBlock>().SelectMany(t => t.StrippedImages ?? []))
                state.Failures.Add($"{url}: an image inside a text is not supported. Put it on a line of its own as ![description](url). The image was left out.");

            foreach (var image in draft.No.Concat(draft.En ?? []).OfType<ImageBlock>())
            {
                if (string.IsNullOrWhiteSpace(image.Alt))
                {
                    state.Failures.Add($"{image.Url}: missing alt text. Write it as ![description](url). The line was left out.");
                    continue;
                }
                var (id, error) = await state.ResolveAsync(this, image.Url, ct);
                if (id == null) state.Failures.Add($"{image.Url}: {error} The line was left out.");
            }

            if (!string.IsNullOrWhiteSpace(coverUrl))
            {
                var (id, error) = await state.ResolveAsync(this, coverUrl, ct);
                if (id == null) state.Failures.Add($"Cover image {coverUrl}: {error} {coverKept}");
            }
        }

        /// <summary>The input for the draft, the error keys of its blocks, and what happened to each locale's hidden blocks.</summary>
        private sealed record Built(
            ArticleInput Input, List<LocaleBlocks> Blocks,
            IReadOnlyList<int> KeptHidden, IReadOnlyList<int> Ignored,
            IReadOnlyList<int> KeptHiddenEn, IReadOnlyList<int> IgnoredEn);

        /// <summary>
        /// The input for the draft. <paramref name="current"/> is the article inside the save on an update, or null on
        /// create. It gives the English translation to keep, the hidden blocks and the image settings that carry over.
        /// Pure, because the save can run it more than once.
        /// </summary>
        private Built Build(Draft draft, ImageState state, Article? current, string? slug, string? cover)
        {
            var translations = new List<ArticleTranslationInput>();
            var blocks = new List<LocaleBlocks>();

            var no = Sections(draft.No, state, Existing(current, Locales.Default));
            translations.Add(new(Locales.Default, draft.Title ?? "", draft.Summary ?? "", no.Json));
            blocks.Add(new(Locales.Default, no.Kinds));

            MergedSections? en = null;
            if (draft.TitleEn != null)
            {
                en = Sections(draft.En ?? [], state, Existing(current, English));
                translations.Add(new(English, draft.TitleEn, draft.SummaryEn ?? "", en.Json));
                blocks.Add(new(English, en.Kinds));
            }
            else if (current?.Translations.FirstOrDefault(t => t.Locale == English) is { } keep)
            {
                var sections = ArticleMapping.ParseSections(keep.SectionsJson);
                translations.Add(new(English, keep.Title, keep.Summary, sections));
                blocks.Add(new(English, Kinds(sections)));
            }

            return new Built(new ArticleInput(slug, false, cover, translations), blocks,
                no.KeptHidden, no.Ignored, en?.KeptHidden ?? [], en?.Ignored ?? []);
        }

        private static JsonElement? Existing(Article? article, string locale) =>
            article?.Translations.FirstOrDefault(t => t.Locale == locale) is { } translation
                ? ArticleMapping.ParseSections(translation.SectionsJson)
                : null;

        private static List<string> Kinds(JsonElement sections) =>
            sections.ValueKind != JsonValueKind.Array
                ? []
                : sections.EnumerateArray().Select(s => Str(s, "type") ?? "").ToList();

        private static string? Str(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static bool Visible(JsonElement e) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty("visible", out var v) && v.ValueKind == JsonValueKind.True;

        /// <summary>
        /// The sections of one locale. <see cref="KeptHidden"/> are hidden blocks whose placeholder was missing, so they
        /// were added at the end. <see cref="Ignored"/> are placeholders that named no hidden block.
        /// <see cref="HiddenImagesLeftOut"/> are image lines left out because they would make a new hidden block: the
        /// image is in a hidden block and has no visible block left to reuse in this text.
        /// </summary>
        private sealed record MergedSections(
            JsonElement Json, List<string> Kinds, List<int> KeptHidden, List<int> Ignored, List<string> HiddenImagesLeftOut);

        /// <summary>
        /// The editor's sections for the blocks. Hidden blocks are opaque: a placeholder puts the stored hidden block
        /// back unchanged at its place, and a hidden block without a placeholder is added unchanged at the end, so the
        /// assistant can neither change, remove nor show one. A visible image already in <paramref name="existing"/>
        /// keeps its caption, text and layout. An image found only among the hidden blocks stays hidden. An image that
        /// could not be added is left out, so it never shows as text. With <paramref name="newHiddenImages"/> false, an
        /// image line that would copy a hidden image into a new hidden block is left out too, so no new hidden block is made at all.
        /// </summary>
        private MergedSections Sections(
            IReadOnlyList<MarkdownBlock> markdown, ImageState state, JsonElement? existing, bool newHiddenImages = true)
        {
            var old = existing is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray().ToList() : [];
            var hidden = Enumerable.Range(0, old.Count)
                .Where(i => old[i].ValueKind == JsonValueKind.Object && !Visible(old[i]))
                .ToList();
            var placed = new HashSet<int>();
            var usedImages = new HashSet<int>();
            var ignored = new List<int>();
            var hiddenImagesLeftOut = new List<string>();

            var sections = new List<object>();
            var kinds = new List<string>();
            Dictionary<string, object?>? open = null;

            // Text right after an image that could not be added joins the text the image line went into.
            var afterFailedImage = false;

            void Add(object section, string kind)
            {
                sections.Add(section);
                kinds.Add(kind);
            }

            void Text(string? heading, string body, bool join)
            {
                if (join && open != null)
                {
                    var current = (string)open["body"]!;
                    open["body"] = current.Length == 0 ? body : current + "\n\n" + body;
                    return;
                }
                open = new Dictionary<string, object?>
                {
                    ["id"] = NewId(), ["type"] = "text", ["visible"] = true, ["heading"] = heading, ["body"] = body,
                };
                Add(open, "text");
            }

            foreach (var block in markdown)
            {
                switch (block)
                {
                    case HiddenPlaceholder placeholder:
                        if (hidden.Contains(placeholder.Index) && placed.Add(placeholder.Index))
                            Add(old[placeholder.Index], Str(old[placeholder.Index], "type") ?? "");
                        else
                            ignored.Add(placeholder.Index);
                        open = null;
                        afterFailedImage = false;
                        break;

                    case TextBlock text:
                        Text(text.Heading, text.Body, join: text.Heading == null && afterFailedImage);
                        afterFailedImage = false;
                        break;

                    case ImageBlock image:
                        var imageId = string.IsNullOrWhiteSpace(image.Alt) ? null : state.IdOf(image.Url);
                        if (imageId == null)
                        {
                            // Kept as text the line would show an outside or broken image on the site.
                            afterFailedImage = true;
                            break;
                        }

                        var match = Enumerable.Range(0, old.Count).Cast<int?>().FirstOrDefault(i =>
                            Visible(old[i!.Value]) && !usedImages.Contains(i.Value)
                            && Str(old[i.Value], "type") == "image" && Str(old[i.Value], "imageId") == imageId);
                        var hiddenOnly = match == null && hidden.Any(i => Str(old[i], "type") == "image" && Str(old[i], "imageId") == imageId);
                        if (hiddenOnly && !newHiddenImages)
                        {
                            hiddenImagesLeftOut.Add(image.Url);
                            afterFailedImage = true;
                            break;
                        }
                        var from = match ?? (hiddenOnly ? hidden.First(i => Str(old[i], "type") == "image" && Str(old[i], "imageId") == imageId) : null);
                        if (match != null) usedImages.Add(match.Value);

                        var section = new Dictionary<string, object?>
                        {
                            ["id"] = match != null ? Str(old[match.Value], "id") ?? NewId() : NewId(),
                            ["type"] = "image",
                            ["visible"] = !hiddenOnly,
                            ["imageId"] = imageId,
                            ["alt"] = image.Alt.Trim(),
                            ["layout"] = from == null ? "standard" : Str(old[from.Value], "layout") ?? "standard",
                        };
                        if (from != null && Str(old[from.Value], "caption") is { } caption) section["caption"] = caption;
                        if (from != null && Str(old[from.Value], "text") is { } imageText) section["text"] = imageText;
                        Add(section, "image");
                        open = null;
                        afterFailedImage = false;
                        break;
                }
            }

            // A hidden block the markdown left out is kept, unchanged and hidden, at the end.
            var kept = hidden.Where(i => !placed.Contains(i)).ToList();
            foreach (var i in kept) Add(old[i], Str(old[i], "type") ?? "");

            return new MergedSections(JsonSerializer.SerializeToElement(sections), kinds, kept, ignored, hiddenImagesLeftOut);
        }

        private static string NewId() => Guid.NewGuid().ToString("N");

        /// <summary>The images of one tool call: each URL is resolved once, downloads are capped, and new images are tracked for cleanup.</summary>
        private sealed class ImageState(string? userId)
        {
            private readonly Dictionary<string, (string? Id, string? Error)> _resolved = new(StringComparer.Ordinal);
            private int _downloads;

            public List<string> Failures { get; } = [];
            public List<string> Imported { get; } = [];

            public string? IdOf(string url) => _resolved.TryGetValue(url.Trim(), out var r) ? r.Id : null;

            public string? Cover(string? url) => string.IsNullOrWhiteSpace(url) ? null : IdOf(url);

            public async Task<(string? Id, string? Error)> ResolveAsync(ContentWriteTools tools, string url, CancellationToken ct)
            {
                url = url.Trim();
                if (_resolved.TryGetValue(url, out var known)) return known;

                (string? Id, string? Error) result;
                if (tools.OwnImageId(url) is { } own)
                {
                    result = await tools.ImageExistsAsync(own, ct)
                        ? (own, null)
                        : (null, "That image is not on this site any more.");
                }
                else if (_downloads >= MaxDownloads)
                {
                    result = (null, $"too many images in one call (max {MaxDownloads}). Add the rest in another call or in admin.");
                }
                else
                {
                    _downloads++;
                    var (id, error) = await tools.DownloadAsync(url, userId, ct);
                    if (id != null) Imported.Add(id);
                    result = (id, error);
                }

                _resolved[url] = result;
                return result;
            }
        }

        private Task<bool> ImageExistsAsync(string id, CancellationToken ct) => db.ContentImages.AnyAsync(i => i.Id == id, ct);

        /// <summary>The id of an image this site serves, as get_article links it, or null for any other URL.</summary>
        private string? OwnImageId(string url) => McpLinks.OwnImageId(config, url);

        /// <summary>Downloads and stores the image. A storage or database failure is reported as a failed image, so the draft is still saved.</summary>
        private async Task<(string? Id, string? Error)> DownloadAsync(string url, string? userId, CancellationToken ct)
        {
            try
            {
                var result = await images.FromUrlAsync(url, userId, ct);
                return result.Image != null ? (result.Image.Id, null) : (null, result.Error);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                db.ChangeTracker.Clear();
                LogStoreFailed(logger, ex);
                return (null, "The image could not be stored.");
            }
        }

        [LoggerMessage(Level = LogLevel.Error, Message = "An MCP image import failed while storing the image")]
        private static partial void LogStoreFailed(ILogger logger, Exception exception);
    }
}
