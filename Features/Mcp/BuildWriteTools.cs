using System.ComponentModel;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using SjolystInnovation.AppKit.Mcp;
using altinnendata_api.Constants;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Mcp
{
    /// <summary>
    /// Write tools for computers (PC builds). The assistant creates a computer as an unpublished draft and edits it
    /// while it is a draft as <see cref="BuildService.IsMcpDraftAsync"/> sees it. A change to any other computer is
    /// stored as a <see cref="BuildSuggestion"/> that an admin approves or rejects, and the computer is left as it is.
    /// Every draft write goes through <see cref="BuildService"/> with an MCP change source, so it is never published
    /// and is recorded in the history. Images are resolved before the save, so no download runs inside its transaction.
    /// An instance serves one tool call, so the images it imported belong to that call.
    /// </summary>
    public sealed partial class BuildWriteTools(
        BuildService builds,
        ImageImport images,
        ContentVersionService versions,
        McpCaller caller,
        ApplicationDbContext db,
        IConfiguration config,
        IValidator<BuildToolInput> inputValidator,
        IValidator<CreateBuildDto> buildValidator,
        BuildSuggestionService suggestions,
        ILogger<BuildWriteTools> logger)
    {
        /// <summary>The most images one call downloads. Images already on the site do not count.</summary>
        public const int MaxDownloads = ContentWriteTools.MaxDownloads;

        public const string NotDraftMessage =
            "This computer is published or has been ordered. Use suggest_build_change, and the owner approves it in admin.";

        public const string NotAvailableOnCreate = "A new draft is always available and unsold. Leave availability and soldOn out.";

        public const string DraftSuggestionMessage = "This computer is a draft. Use update_build_draft.";

        public const int MaxPendingSuggestions = 10;

        public static readonly string TooManySuggestions =
            $"This computer already has {MaxPendingSuggestions} suggestions waiting for the owner. Wait until the owner has handled them.";

        public const string NothingChanged = "The suggestion changes nothing.";

        public const string ReasonMissing = "Give a reason for the change. The owner reads it before approving.";

        public static readonly string ReasonTooLong = $"The reason is too long (max {BuildSuggestion.MaxReasonLength} characters).";

        public const string UpdatedAtMissing =
            "Give the updatedAt you read with get_build, so a change made since is not overwritten.";

        private const string InputHelp =
            "The computer as JSON. Fields: category, availability (Available, Reserved or Sold), buildClassId, priceNok, builtOn and soldOn (yyyy-mm-dd), finnUrl, sortOrder, translations (locale \"no\" or \"en\", title, summary, description), components (componentPartId from list_catalog or a name, componentCategoryId, componentConditionId from list_conditions, details, sortOrder, translations), images (each { \"id\": existing image id } or { \"url\": public https URL, at most 20 downloads per call }) and clear (fields to set empty, exact case-sensitive names: category, buildClassId, priceNok, builtOn, soldOn, finnUrl). A field left out keeps its value. A list that is given replaces the whole list.";

        /// <summary>The images this call downloaded and stored, removed again when the save does not happen.</summary>
        private readonly List<string> _imported = [];

        [McpServerTool(Name = "create_build_draft", Title = "Create a computer draft", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
        [Description("Creates a computer as an unpublished draft. It is never published by this tool. Before writing, read two or three published computers with get_build and match their title, summary and description style in Norwegian and English. Look up parts with list_catalog and conditions with list_conditions before adding new parts. A Norwegian translation is required. A new draft is always available and unsold, so leave availability and soldOn out. Returns id, slug, updatedAt, the admin link and failed images.")]
        [Authorize(Policy = AppKitMcpPolicies.Write)]
        public async Task<CallToolResult> CreateBuildDraft(
            RequestContext<CallToolRequestParams> request,
            [Description(InputHelp)] BuildToolInput build,
            CancellationToken ct = default)
        {
            if (await CheckInputAsync(build, ct) is { } refused) return refused;
            // A sold build is not a draft, so the assistant could never edit it again. Only the name counts, never a number.
            if (build.SoldOn != null
                || (build.Availability != null && !string.Equals(build.Availability, nameof(BuildAvailability.Available), StringComparison.OrdinalIgnoreCase)))
                return ToolResults.Error(NotAvailableOnCreate);

            var source = await caller.SourceAsync(request.User, ct);
            var failures = new List<string>();
            try
            {
                var imageIds = build.Images is null ? [] : await ResolveImagesAsync(build.Images, source.UserId, failures, ct);
                // An empty build as the base, so create and update make the input the same way.
                var input = build.MergeOnto(new PcBuild { Slug = "" }, imageIds);

                var result = await builds.CreateAsync(input, source, ct);
                if (!result.Succeeded)
                {
                    await CleanUpAsync(0);
                    return Refusal(result, "The computer could not be created.", input);
                }
                return Saved(result.Value!, failures);
            }
            catch
            {
                await CleanUpAsync(0);
                throw;
            }
        }

        [McpServerTool(Name = "update_build_draft", Title = "Update a computer draft", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
        [Description("Changes a computer draft. It is never published by this tool. Any other computer is refused. Use suggest_build_change for it. Give the updatedAt from get_build or the last save. If the computer changed since, nothing is saved, so read it again. Returns id, slug, the new updatedAt, the admin link and failed images.")]
        [Authorize(Policy = AppKitMcpPolicies.Write)]
        public async Task<CallToolResult> UpdateBuildDraft(
            RequestContext<CallToolRequestParams> request,
            [Description("The computer id.")] int id,
            [Description("The changes. " + InputHelp)] BuildToolInput build,
            [Description("The updatedAt that get_build returned, as it was given.")] DateTime? updatedAt = null,
            CancellationToken ct = default)
        {
            if (updatedAt == null) return ToolResults.Error(UpdatedAtMissing);
            if (await CheckInputAsync(build, ct) is { } refused) return refused;

            // A cheap early answer, so a computer that is not a draft costs no downloads. The service checks again under the lock.
            var current = await db.PcBuilds.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct);
            if (current == null) return ToolResults.Error(NotFound(id));
            if (!await BuildService.IsMcpDraftAsync(db, current, ct)) return ToolResults.Error(NotDraftMessage);

            var source = await caller.SourceAsync(request.User, ct);
            var failures = new List<string>();
            try
            {
                var imageIds = build.Images is null ? [] : await ResolveImagesAsync(build.Images, source.UserId, failures, ct);

                CreateBuildDto? merged = null;
                var result = await builds.UpdateAsync(id, loaded =>
                {
                    merged = build.MergeOnto(loaded, imageIds);
                    return merged;
                }, updatedAt, source, BuildWriteRule.DraftOnly, null, ct);

                if (!result.Succeeded)
                {
                    await CleanUpAsync(id);
                    return Refusal(result, NotFound(id), merged);
                }
                return Saved(result.Value!, failures);
            }
            catch
            {
                await CleanUpAsync(id);
                throw;
            }
        }

        [McpServerTool(Name = "suggest_build_change", Title = "Suggest a change to a computer", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
        [Description("Suggests a change to a computer that is published, ordered or sold. The computer is never published or changed by this tool. The owner approves or rejects the suggestion in admin. A reason is required. At most 10 suggestions wait per computer. A draft is refused. Use update_build_draft for it. Give the updatedAt from get_build. If the computer changed since, nothing is stored, so read it again. Returns the suggestion id, its status and failed images.")]
        [Authorize(Policy = AppKitMcpPolicies.Write)]
        public async Task<CallToolResult> SuggestBuildChange(
            RequestContext<CallToolRequestParams> request,
            [Description("The computer id.")] int id,
            [Description("The changes. " + InputHelp)] BuildToolInput build,
            [Description("Required. Why the change is needed, at most 1000 characters. The owner reads it before approving.")] string? reason = null,
            [Description("The updatedAt that get_build returned, as it was given.")] DateTime? updatedAt = null,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(reason)) return ToolResults.Error(ReasonMissing);
            reason = reason.Trim();
            if (reason.Length > BuildSuggestion.MaxReasonLength) return ToolResults.Error(ReasonTooLong);
            if (updatedAt == null) return ToolResults.Error(UpdatedAtMissing);
            if (await CheckInputAsync(build, ct) is { } refused) return refused;

            // No row lock: nothing changes on the build here. Approval checks the build again under its lock.
            var current = await BuildQueries.FindWithGraphAsync(db, b => b.Id == id, ct);
            if (current == null) return ToolResults.Error(NotFound(id));
            if (current.HeldByOrderId != null) return ToolResults.Error(BuildService.HeldMessage);
            if (await BuildService.IsMcpDraftAsync(db, current, ct)) return ToolResults.Error(DraftSuggestionMessage);
            if (!BuildService.SameMillisecond(updatedAt.Value, current.UpdatedAt)) return ToolResults.Error(ToolErrors.Changed);
            // Suggestions that can no longer be approved do not count.
            await suggestions.MarkStaleAsync(id, ct);
            if (await db.BuildSuggestions.CountAsync(s => s.PcBuildId == id && s.Status == BuildSuggestionStatus.Pending, ct) >= MaxPendingSuggestions)
                return ToolResults.Error(TooManySuggestions);

            var source = await caller.SourceAsync(request.User, ct);
            var failures = new List<string>();
            try
            {
                var imageIds = build.Images is null ? [] : await ResolveImagesAsync(build.Images, source.UserId, failures, ct);
                var merged = build.MergeOnto(current, imageIds);
                // Stored as a save stores it, so "NO" and "no" are one locale when the fields are compared. An
                // unsupported locale is kept as given, so the validator still refuses it.
                merged.Translations = merged.Translations
                    .Select(t => new BuildTranslationInput
                    {
                        Locale = Locales.IsSupported(t.Locale?.Trim()) ? Locales.Normalize(t.Locale) : t.Locale!,
                        Title = t.Title,
                        Summary = t.Summary,
                        Description = t.Description
                    })
                    .ToList();
                var snapshot = BuildSnapshot.FromInput(merged);
                var input = snapshot.ToInput();
                // The build the input was merged onto. Approval applies only the fields where the two differ.
                var baseline = JsonSerializer.Serialize(BuildSnapshot.From(current), ContentVersionService.SnapshotOptions);
                if (JsonSerializer.Serialize(snapshot, ContentVersionService.SnapshotOptions) == baseline)
                {
                    await CleanUpAsync(id);
                    return ToolResults.Error(failures.Count == 0 ? NothingChanged : $"{NothingChanged} {string.Join(" ", failures)}");
                }

                var validation = await buildValidator.ValidateAsync(input, ct);
                if (!validation.IsValid)
                {
                    await CleanUpAsync(id);
                    var blocks = input.Translations.Select(t => new LocaleBlocks(Locales.Normalize(t.Locale), [])).ToList();
                    return ToolErrors.Invalid(validation.ToDictionary(), blocks);
                }
                // A suggestion that names a missing class, condition, part or category could never be approved.
                if ((await builds.UnknownReferenceAsync(input, ct) ?? await builds.UnknownCatalogReferenceAsync(input, ct)) is { } unknown)
                {
                    await CleanUpAsync(id);
                    return ToolResults.Error(unknown);
                }

                var suggestion = new BuildSuggestion
                {
                    PcBuildId = id,
                    BaseUpdatedAt = current.UpdatedAt,
                    Snapshot = JsonSerializer.Serialize(snapshot, ContentVersionService.SnapshotOptions),
                    BaseSnapshot = baseline,
                    Reason = reason,
                    Status = BuildSuggestionStatus.Pending,
                    CreatedByUserId = source.UserId,
                    ClientName = source.ClientName ?? "MCP client",
                    CreatedAt = DateTime.UtcNow,
                    Images = snapshot.ImageIds.Distinct(StringComparer.Ordinal)
                        .Select(imageId => new BuildSuggestionImage { ContentImageId = imageId }).ToList(),
                };
                db.BuildSuggestions.Add(suggestion);
                await db.SaveChangesAsync(ct);

                return ToolResults.Ok(new
                {
                    suggestion.Id,
                    BuildId = id,
                    suggestion.Status,
                    ImageFailures = failures,
                });
            }
            catch
            {
                await CleanUpAsync(id);
                throw;
            }
        }

        /// <summary>
        /// The image ids for <paramref name="refs"/>, in their order, each id once where it first appears. An id reference is kept as it is: check ids first
        /// with <see cref="UnknownImageIdsAsync"/>. A URL of this site's own image becomes that image's id. Any other
        /// URL is downloaded, at most <see cref="MaxDownloads"/> per call. A URL that cannot be added is left out and
        /// described in <paramref name="failures"/>. Run it before the save, never inside it.
        /// </summary>
        public async Task<IReadOnlyList<string>> ResolveImagesAsync(
            IReadOnlyList<BuildImageRef> refs, string? userId, List<string> failures, CancellationToken ct)
        {
            var ids = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var resolved = new Dictionary<string, (string? Id, string? Error)>(StringComparer.Ordinal);
            var downloads = 0;

            foreach (var image in refs)
            {
                if (!string.IsNullOrWhiteSpace(image.Id))
                {
                    if (seen.Add(image.Id.Trim())) ids.Add(image.Id.Trim());
                    continue;
                }

                var url = image.Url!.Trim();
                if (!resolved.TryGetValue(url, out var result))
                {
                    if (McpLinks.OwnImageId(config, url) is { } own)
                    {
                        result = await db.ContentImages.AnyAsync(i => i.Id == own, ct)
                            ? (own, null)
                            : (null, "That image is not on this site any more.");
                    }
                    else if (downloads >= MaxDownloads)
                    {
                        result = (null, $"too many images in one call (max {MaxDownloads}). Add the rest in another call or in admin.");
                    }
                    else
                    {
                        downloads++;
                        result = await DownloadAsync(url, userId, ct);
                    }
                    resolved[url] = result;
                }

                if (result.Id != null)
                {
                    if (seen.Add(result.Id)) ids.Add(result.Id);
                }
                else failures.Add($"{url}: {result.Error} The image was left out.");
            }

            return ids;
        }

        /// <summary>The ids in <paramref name="refs"/> that name no stored image.</summary>
        public async Task<IReadOnlyList<string>> UnknownImageIdsAsync(IReadOnlyList<BuildImageRef> refs, CancellationToken ct)
        {
            var given = refs.Where(r => !string.IsNullOrWhiteSpace(r.Id)).Select(r => r.Id!.Trim()).Distinct(StringComparer.Ordinal).ToList();
            if (given.Count == 0) return [];
            var known = await db.ContentImages.Where(i => given.Contains(i.Id)).Select(i => i.Id).ToListAsync(ct);
            return given.Except(known, StringComparer.Ordinal).ToList();
        }

        /// <summary>The tool error for an input that is not valid or names an image that does not exist, or null when it is fine.</summary>
        private async Task<CallToolResult?> CheckInputAsync(BuildToolInput? input, CancellationToken ct)
        {
            if (input is null) return ToolResults.Error("Give the computer as the build object.");
            var validation = await inputValidator.ValidateAsync(input, ct);
            if (!validation.IsValid) return ToolErrors.Invalid(validation.ToDictionary(), []);

            if (input.Images is not null && await UnknownImageIdsAsync(input.Images, ct) is { Count: > 0 } unknown)
            {
                return ToolResults.Error(
                    $"No image with id {string.Join(", ", unknown)}. Use the image ids that get_build returned, or give a url instead.");
            }
            return null;
        }

        private static string NotFound(int id) => $"No build with id {id}.";

        /// <summary>The tool error for a save that did not happen. <paramref name="input"/> names the translations in validation messages.</summary>
        private static CallToolResult Refusal(ServiceResult<BuildAdminDto> result, string notFound, CreateBuildDto? input)
        {
            if (result.PublishedRefused) return ToolResults.Error(NotDraftMessage);
            if (result.NotFound) return ToolResults.Error(notFound);
            if (result.Conflict != null) return ToolResults.Error(ToolErrors.Changed);
            if (result.Error != null) return ToolResults.Error(result.Error);

            var blocks = (input?.Translations ?? []).Select(t => new LocaleBlocks(Locales.Normalize(t.Locale), [])).ToList();
            return ToolErrors.Invalid(result.ValidationErrors ?? new Dictionary<string, string[]>(), blocks);
        }

        private CallToolResult Saved(BuildAdminDto build, List<string> failures) => ToolResults.Ok(new
        {
            build.Id,
            build.Slug,
            UpdatedAt = ContentReadTools.UtcMillis(build.UpdatedAt),
            AdminUrl = McpLinks.AdminBuild(config, build.Id),
            ImageFailures = failures,
        });

        /// <summary>Removes the images this call stored, when the save did not happen. Never throws.</summary>
        private async Task CleanUpAsync(int buildId)
        {
            if (_imported.Count == 0) return;
            db.ChangeTracker.Clear();
            await versions.CleanUpImagesAsync(ContentEntityTypes.Build, buildId, _imported);
        }

        /// <summary>Downloads and stores the image. A storage or database failure is reported as a failed image, so the build is still saved.</summary>
        private async Task<(string? Id, string? Error)> DownloadAsync(string url, string? userId, CancellationToken ct)
        {
            try
            {
                var result = await images.FromUrlAsync(url, userId, ct);
                if (result.Image == null) return (null, result.Error);
                _imported.Add(result.Image.Id);
                return (result.Image.Id, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                db.ChangeTracker.Clear();
                LogStoreFailed(logger, ex);
                return (null, "The image could not be stored.");
            }
        }

        [LoggerMessage(Level = LogLevel.Error, Message = "An MCP build image import failed while storing the image")]
        private static partial void LogStoreFailed(ILogger logger, Exception exception);
    }
}
