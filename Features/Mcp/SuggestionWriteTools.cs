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
using altinnendata_api.Features.Suggestions;
using altinnendata_api.Helpers;

namespace altinnendata_api.Features.Mcp
{
    /// <summary>
    /// The suggest tools for published articles and FAQ items. A suggestion is stored as a <c>ContentSuggestion</c> and
    /// the item is left as it is. The base is the item as read in the call, and the proposal is the base with the given
    /// fields merged the way update_article_draft merges them. Hidden blocks come from the base unchanged, and an image
    /// line that would make a new hidden block is left out, so a proposal never holds hidden content from the assistant.
    /// The owner approves or rejects the suggestion in admin.
    /// </summary>
    public sealed partial class ContentWriteTools
    {
        public const string ArticleDraftMessage = "This article is a draft. Use update_article_draft.";

        public const string FaqDraftMessage = "This question is a draft. Use update_faq_item.";

        public const string ArticleTooLongMessage =
            "This article is too long to change through a suggestion. Edit the body in admin.";

        public const string ArticleUpdatedAtMissing =
            "Give the updatedAt you read with get_article, so a change made since is not overwritten.";

        public const string FaqUpdatedAtMissing =
            "Give the updatedAt you read with list_faq, so a change made since is not overwritten.";

        public static readonly string TooManyArticleSuggestions = SuggestionToolText.TooMany("This article");

        public static readonly string TooManyFaqSuggestions = SuggestionToolText.TooMany("This question");

        public const string HiddenImageLeftOut =
            "the image is only in a hidden block, which only the owner can change. The line was left out.";

        private const string ReasonHelp =
            "Required. Why the change is needed, at most 1000 characters. The owner reads it before approving.";

        [McpServerTool(Name = "suggest_article_change", Title = "Suggest a change to an article", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
        [Description("Suggests a change to a published article. The article is never published or changed by this tool. The owner approves or rejects the suggestion in admin. Give only the fields to change. A field left out keeps its value. A reason is required. A draft is refused. Use update_article_draft. Give the updatedAt from get_article. If the article changed since, nothing is stored. A body change is refused when get_article cuts the text. Returns the suggestion id and failed images.")]
        [Authorize(Policy = AppKitMcpPolicies.Write)]
        public async Task<CallToolResult> SuggestArticleChange(
            RequestContext<CallToolRequestParams> request,
            [Description("The article id.")] int id,
            [Description("The updatedAt that get_article returned, as it was given.")] DateTime? updatedAt = null,
            [Description(ReasonHelp)] string? reason = null,
            [Description("Optional new Norwegian title, at most 200 characters.")] string? title = null,
            [Description("Optional new Norwegian summary, at most 300 characters.")] string? summary = null,
            [Description("Optional new Norwegian body. Left out keeps the body. " + MarkdownHelp + HiddenHelp)] string? markdown = null,
            [Description("Optional new English title. Needed with summaryEn or markdownEn when the article has no English translation.")] string? titleEn = null,
            [Description("Optional new English summary.")] string? summaryEn = null,
            [Description("Optional new English body, in the same markdown format.")] string? markdownEn = null,
            [Description("Optional https URL of a new cover image. Left out keeps the current cover.")] string? coverImageUrl = null,
            CancellationToken ct = default)
        {
            // No row lock: nothing changes on the article here. Approval checks the article again under its lock.
            var current = await db.Articles.AsNoTracking().Include(a => a.Translations).FirstOrDefaultAsync(a => a.Id == id, ct);
            if (current == null) return ToolResults.Error($"No article with id {id}.");
            if (!current.Published) return ToolResults.Error(ArticleDraftMessage);
            if (updatedAt == null) return ToolResults.Error(ArticleUpdatedAtMissing);
            if (!Timestamps.SameMillisecond(updatedAt.Value, current.UpdatedAt)) return ToolResults.Error(ToolErrors.Changed);
            // The same rule get_article cuts by, so a body the assistant could not read in full is never replaced.
            if ((markdown != null || markdownEn != null)
                && await new ContentReadTools(db, config, suggestions).ReadArticleAsync(id, ct) is { } read
                && (read.Json == null || read.Cut))
                return ToolResults.Error(ArticleTooLongMessage);

            var (checkedReason, reasonError) = SuggestionToolText.CheckReason(reason);
            if (reasonError != null) return ToolResults.Error(reasonError);
            if (current.Translations.All(t => t.Locale != English) && EnglishMissingTitle(titleEn, summaryEn, markdownEn) is { } englishError)
                return englishError;

            var noBlocks = markdown == null ? null : Blocks(markdown);
            var enBlocks = markdownEn == null ? null : Blocks(markdownEn);
            var draft = new Draft(title ?? "", summary ?? "", noBlocks ?? [], titleEn, summaryEn, enBlocks);
            if (TooManyBlocks(draft) is { } tooMany) return tooMany;
            // Checked before any download. Suggestions that can no longer be approved do not count.
            if (await suggestions.CountPendingAsync(ContentEntityTypes.Article, id, ct) >= SuggestionService.MaxPendingPerItem)
                return ToolResults.Error(TooManyArticleSuggestions);

            var source = await caller.SourceAsync(request.User, ct);
            var state = new ImageState(source.UserId);
            try
            {
                await ResolveImagesAsync(draft, coverImageUrl, state, "The cover was not changed.", ct);

                var baseline = ArticleService.Snapshot(current);
                var no = MergeLocale(baseline, Locales.Default, title, summary, noBlocks, state);
                var en = MergeLocale(baseline, English, titleEn, summaryEn, enBlocks, state);
                var translations = baseline.Translations
                    .Where(t => t.Locale != no.Translation?.Locale && t.Locale != en.Translation?.Locale)
                    .Concat(new[] { no.Translation, en.Translation }.OfType<ArticleSnapshotTranslation>())
                    .OrderBy(t => Array.IndexOf(Locales.Supported, t.Locale) is var i and >= 0 ? i : int.MaxValue)
                    .ToList();
                var proposed = baseline with
                {
                    CoverImageId = state.Cover(coverImageUrl) ?? baseline.CoverImageId,
                    Translations = translations,
                };

                var failures = state.Failures
                    .Concat((no.Merged?.HiddenImagesLeftOut ?? []).Concat(en.Merged?.HiddenImagesLeftOut ?? [])
                        .Select(url => $"{url}: {HiddenImageLeftOut}"))
                    .ToList();

                var baseJson = JsonSerializer.Serialize(baseline, ContentVersionService.SnapshotOptions);
                var proposedJson = JsonSerializer.Serialize(proposed, ContentVersionService.SnapshotOptions);
                if (SuggestionService.ChangesNothing(baseJson, proposedJson))
                {
                    await CleanUpAsync(state, id);
                    return ToolResults.Error(failures.Count == 0
                        ? SuggestionToolText.NothingChanged
                        : $"{SuggestionToolText.NothingChanged} {string.Join(" ", failures)}");
                }

                // Approval saves through the same validator, so a suggestion it would refuse is refused now.
                var input = ArticleService.ToInput(proposed);
                var validation = await articleValidator.ValidateAsync(input, ct);
                if (!validation.IsValid)
                {
                    await CleanUpAsync(state, id);
                    var blocks = input.Translations.Select(t => new LocaleBlocks(t.Locale, Kinds(t.Sections))).ToList();
                    return ToolErrors.Invalid(validation.ToDictionary(), blocks);
                }

                var created = await suggestions.CreateAsync(ContentEntityTypes.Article, id, current.UpdatedAt, baseJson, proposedJson,
                    ArticleService.ImageIds(proposed), checkedReason!, source, ct);
                if (created.Suggestion is not { } suggestion)
                {
                    await CleanUpAsync(state, id);
                    return ToolResults.Error(CreateRefusal(created.Outcome, $"No article with id {id}.", TooManyArticleSuggestions));
                }

                return ToolResults.Ok(new
                {
                    suggestion.Id,
                    ArticleId = id,
                    suggestion.Status,
                    ImageFailures = failures,
                    KeptHiddenBlocks = no.Merged?.KeptHidden ?? [],
                    IgnoredPlaceholders = no.Merged?.Ignored ?? [],
                    KeptHiddenBlocksEn = en.Merged?.KeptHidden ?? [],
                    IgnoredPlaceholdersEn = en.Merged?.Ignored ?? [],
                });
            }
            catch
            {
                await CleanUpAsync(state, id);
                throw;
            }
        }

        [McpServerTool(Name = "suggest_faq_change", Title = "Suggest a change to a FAQ item", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
        [Description("Suggests a change to a published FAQ item. The item is never published or changed by this tool. The owner approves or rejects the suggestion in admin. Give only the fields to change. A field left out keeps its value. A reason is required. A draft is refused. Use update_faq_item. Give the updatedAt from list_faq. If the item changed since, nothing is stored. Returns the suggestion id.")]
        [Authorize(Policy = AppKitMcpPolicies.Write)]
        public async Task<CallToolResult> SuggestFaqChange(
            RequestContext<CallToolRequestParams> request,
            [Description("The FAQ item id.")] int id,
            [Description("The updatedAt that list_faq returned, as it was given.")] DateTime? updatedAt = null,
            [Description(ReasonHelp)] string? reason = null,
            [Description("Optional new Norwegian question, at most 200 characters.")] string? question = null,
            [Description("Optional new Norwegian answer as plain text, at most 4000 characters.")] string? answer = null,
            [Description("Optional new English question. Give it together with answerEn when the item has no English translation.")] string? questionEn = null,
            [Description("Optional new English answer. Give it together with questionEn when the item has no English translation.")] string? answerEn = null,
            CancellationToken ct = default)
        {
            var current = await db.FaqItems.AsNoTracking().Include(f => f.Translations).FirstOrDefaultAsync(f => f.Id == id, ct);
            if (current == null) return ToolResults.Error($"No FAQ item with id {id}.");
            if (!current.IsPublished) return ToolResults.Error(FaqDraftMessage);
            if (updatedAt == null) return ToolResults.Error(FaqUpdatedAtMissing);
            if (!Timestamps.SameMillisecond(updatedAt.Value, current.UpdatedAt)) return ToolResults.Error(ToolErrors.Changed);

            var (checkedReason, reasonError) = SuggestionToolText.CheckReason(reason);
            if (reasonError != null) return ToolResults.Error(reasonError);
            if (current.Translations.All(t => t.Locale != English) && EnglishPair(questionEn, answerEn) is { } englishError)
                return englishError;

            var baseline = FaqService.Snapshot(current);
            var translations = baseline.Translations.ToList();
            MergeFaq(translations, Locales.Default, question, answer);
            MergeFaq(translations, English, questionEn, answerEn);
            var proposed = baseline with
            {
                Translations = translations
                    .OrderBy(t => Array.IndexOf(Locales.Supported, t.Locale) is var i and >= 0 ? i : int.MaxValue)
                    .ToList(),
            };

            var baseJson = JsonSerializer.Serialize(baseline, ContentVersionService.SnapshotOptions);
            var proposedJson = JsonSerializer.Serialize(proposed, ContentVersionService.SnapshotOptions);
            if (SuggestionService.ChangesNothing(baseJson, proposedJson)) return ToolResults.Error(SuggestionToolText.NothingChanged);

            var input = FaqService.ToInput(proposed);
            var validation = await faqValidator.ValidateAsync(input, ct);
            if (!validation.IsValid) return ToolErrors.Invalid(validation.ToDictionary(), FaqBlocks(input.Translations));

            var source = await caller.SourceAsync(request.User, ct);
            var created = await suggestions.CreateAsync(ContentEntityTypes.Faq, id, current.UpdatedAt, baseJson, proposedJson,
                [], checkedReason!, source, ct);
            if (created.Suggestion is not { } suggestion)
                return ToolResults.Error(CreateRefusal(created.Outcome, $"No FAQ item with id {id}.", TooManyFaqSuggestions));

            return ToolResults.Ok(new { suggestion.Id, FaqItemId = id, suggestion.Status });
        }

        /// <summary>One locale of an article suggestion, and how its markdown was merged when a body was given.</summary>
        private sealed record MergedLocale(ArticleSnapshotTranslation? Translation, MergedSections? Merged);

        /// <summary>
        /// The translation for <paramref name="locale"/> with the given fields, or no translation when none is given.
        /// A field left out keeps its value. A given body is merged with the base sections the way update_article_draft
        /// merges it. When that body differs from the base only in block ids, the base sections are kept as they are.
        /// </summary>
        private MergedLocale MergeLocale(
            ArticleSnapshot baseline, string locale, string? title, string? summary, IReadOnlyList<MarkdownBlock>? blocks, ImageState state)
        {
            if (title == null && summary == null && blocks == null) return new MergedLocale(null, null);
            var existing = baseline.Translations.FirstOrDefault(t => t.Locale == locale);

            MergedSections? merged = null;
            JsonElement sections;
            if (blocks == null)
            {
                sections = existing?.Sections ?? JsonSerializer.SerializeToElement(Array.Empty<object>());
            }
            else
            {
                merged = Sections(blocks, state, existing?.Sections, newHiddenImages: false);
                sections = existing != null && SameButIds(existing.Sections, merged.Json) ? existing.Sections : merged.Json;
            }

            return new MergedLocale(
                new ArticleSnapshotTranslation(locale, title ?? existing?.Title ?? "", summary ?? existing?.Summary ?? "", sections),
                merged);
        }

        /// <summary>True when the two section lists differ at most in their block ids and in fields that are null or missing.</summary>
        private static bool SameButIds(JsonElement a, JsonElement b)
        {
            if (a.ValueKind != JsonValueKind.Array || b.ValueKind != JsonValueKind.Array) return false;
            var left = a.EnumerateArray().Select(Canon).ToList();
            var right = b.EnumerateArray().Select(Canon).ToList();
            return left.SequenceEqual(right, StringComparer.Ordinal);
        }

        private static string Canon(JsonElement section) =>
            section.ValueKind != JsonValueKind.Object
                ? JsonSerializer.Serialize(section)
                : string.Join("\n", section.EnumerateObject()
                    .Where(p => p.Name != "id" && p.Value.ValueKind != JsonValueKind.Null)
                    .OrderBy(p => p.Name, StringComparer.Ordinal)
                    .Select(p => p.Name + "=" + JsonSerializer.Serialize(p.Value)));

        /// <summary>Puts the given question and answer of <paramref name="locale"/> into <paramref name="translations"/>. A field left out keeps its value.</summary>
        private static void MergeFaq(List<FaqSnapshotTranslation> translations, string locale, string? question, string? answer)
        {
            if (question == null && answer == null) return;
            var index = translations.FindIndex(t => t.Locale == locale);
            var existing = index >= 0 ? translations[index] : null;
            var merged = new FaqSnapshotTranslation(locale, question ?? existing?.Question ?? "", answer ?? existing?.Answer ?? "");
            if (index >= 0) translations[index] = merged;
            else translations.Add(merged);
        }

        private static string CreateRefusal(SuggestionCreateOutcome outcome, string notFound, string tooMany) => outcome switch
        {
            SuggestionCreateOutcome.NotFound => notFound,
            SuggestionCreateOutcome.TooMany => tooMany,
            SuggestionCreateOutcome.NothingChanged => SuggestionToolText.NothingChanged,
            _ => ToolErrors.Changed,
        };
    }
}
