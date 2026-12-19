using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using SjolystInnovation.AppKit.Mcp;
using altinnendata_api.Constants;
using altinnendata_api.Features.Articles;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.Faq;
using altinnendata_api.Models;
using altinnendata_api.Services;

namespace altinnendata_api.Features.Mcp
{
    /// <summary>Links the tools hand back: the admin editor, the public pages and the public image address.</summary>
    public static class McpLinks
    {
        public static string AdminArticle(IConfiguration config, int id) =>
            $"{SiteLinks.BaseUrl(config)}/{Locales.Default}/admin/articles?edit={id}";

        public static string AdminFaq(IConfiguration config, int id) =>
            $"{SiteLinks.BaseUrl(config)}/{Locales.Default}/admin/faq?edit={id}";

        public static string Article(IConfiguration config, string slug) =>
            $"{SiteLinks.BaseUrl(config)}/{Locales.Default}/articles/{Uri.EscapeDataString(slug)}";

        /// <summary>The address the site serves a content image at.</summary>
        public static string Image(IConfiguration config, string imageId) =>
            $"{ImageBase(config)}{Uri.EscapeDataString(imageId)}";

        public static string ImageBase(IConfiguration config) => $"{SiteLinks.BaseUrl(config)}/content-images/";
    }

    /// <summary>
    /// Read tools for an AI assistant. They give site content and catalog facts, never orders, customers, users,
    /// enquiries or the change history.
    /// </summary>
    public sealed class ContentReadTools(ApplicationDbContext db, IConfiguration config)
    {
        /// <summary>A result larger than this is cut down, so it fits in the assistant's context.</summary>
        public const int MaxResultChars = 100_000;

        private const string Truncated =
            "The text is too long to return in full and was cut. Edit this article in admin, and do not send this text back with update_article_draft.";

        [McpServerTool(Name = "list_articles", Title = "List articles", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
        [Description("Lists the site's articles as short summaries: id, slug, Norwegian title and summary, whether it is published, dates, languages and the admin link. Use get_article for the full text.")]
        [Authorize(Policy = AppKitMcpPolicies.Read)]
        public async Task<CallToolResult> ListArticles(
            [Description("Which articles to list: \"all\" (default), \"published\" or \"draft\".")] string status = "all",
            CancellationToken ct = default)
        {
            var query = db.Articles.AsNoTracking();
            switch (status?.Trim().ToLowerInvariant())
            {
                case null or "" or "all":
                    break;
                case "published":
                    query = query.Where(a => a.Published);
                    break;
                case "draft":
                    query = query.Where(a => !a.Published);
                    break;
                default:
                    return ToolResults.Error("status must be \"all\", \"published\" or \"draft\".");
            }

            var rows = await query
                .OrderByDescending(a => a.UpdatedAt).ThenByDescending(a => a.Id)
                .Select(a => new
                {
                    a.Id, a.Slug, a.Published, a.PublishedAt, a.UpdatedAt,
                    Translations = a.Translations.OrderBy(t => t.Id).Select(t => new { t.Locale, t.Title, t.Summary }).ToList(),
                })
                .AsSingleQuery()
                .ToListAsync(ct);

            return ToolResults.Ok(rows.Select(a =>
            {
                var main = a.Translations.FirstOrDefault(t => t.Locale == Locales.Default) ?? a.Translations.FirstOrDefault();
                return new
                {
                    a.Id,
                    a.Slug,
                    Title = main?.Title ?? a.Slug,
                    Summary = main?.Summary ?? "",
                    a.Published,
                    a.PublishedAt,
                    a.UpdatedAt,
                    Locales = Locales.Supported.Where(l => a.Translations.Any(t => t.Locale == l)).ToList(),
                    AdminUrl = McpLinks.AdminArticle(config, a.Id),
                };
            }));
        }

        [McpServerTool(Name = "get_article", Title = "Get an article", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
        [Description("Gets one article with every translation. The body is markdown: a \"## heading\" starts a text block, and an image line \"![alt](url)\" is an image block. Send the same markdown to update_article_draft to change a draft.")]
        [Authorize(Policy = AppKitMcpPolicies.Read)]
        public async Task<CallToolResult> GetArticle([Description("The article id.")] int id, CancellationToken ct = default)
        {
            var row = await ArticleQueries.FindForEditAsync(id, db, ct);
            if (row == null) return ToolResults.Error($"No article with id {id}.");
            var article = ArticleMapping.ToAdmin(row);

            var translations = article.Translations
                .Select(t => new ArticleText(t.Locale, t.Title, t.Summary, Markdown(t.Sections)))
                .ToList();
            var total = translations.Sum(t => t.Markdown.Length);
            var truncated = total > MaxResultChars - 10_000;
            if (truncated)
            {
                var each = (MaxResultChars - 10_000) / Math.Max(1, translations.Count);
                translations = translations.Select(t => t.Markdown.Length > each ? t with { Markdown = t.Markdown[..each] } : t).ToList();
            }

            return ToolResults.Ok(new
            {
                article.Id,
                article.Slug,
                article.Published,
                article.PublishedAt,
                article.UpdatedAt,
                CoverImageUrl = article.CoverImageId == null ? null : McpLinks.Image(config, article.CoverImageId),
                AdminUrl = McpLinks.AdminArticle(config, article.Id),
                PublicUrl = article.Published ? McpLinks.Article(config, article.Slug) : null,
                Translations = translations,
                Truncated = truncated,
                Note = truncated ? Truncated : null,
            });
        }

        private sealed record ArticleText(string Locale, string Title, string Summary, string Markdown);

        /// <summary>The blocks as markdown, the format the write tools take.</summary>
        internal string Markdown(JsonElement sections)
        {
            if (sections.ValueKind != JsonValueKind.Array) return "";
            var parts = new List<string>();
            foreach (var section in sections.EnumerateArray())
            {
                if (section.ValueKind != JsonValueKind.Object) continue;
                var type = Text(section, "type");
                if (type == "image" && Text(section, "imageId") is { Length: > 0 } imageId)
                {
                    var alt = (Text(section, "alt") ?? "").Replace('\n', ' ').Replace('\r', ' ');
                    parts.Add($"![{alt}]({McpLinks.Image(config, imageId)})");
                }
                else if (type == "text")
                {
                    var block = new StringBuilder();
                    if (Text(section, "heading") is { Length: > 0 } heading) block.Append("## ").Append(heading);
                    if (Text(section, "body") is { Length: > 0 } body)
                    {
                        if (block.Length > 0) block.Append("\n\n");
                        block.Append(body);
                    }
                    if (block.Length > 0) parts.Add(block.ToString());
                }
            }
            return string.Join("\n\n", parts);
        }

        private static string? Text(JsonElement section, string name) =>
            section.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        [McpServerTool(Name = "list_faq", Title = "List FAQ", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
        [Description("Lists every FAQ item in page order with its anchor, whether it is published, each translation's question and answer, and the admin link.")]
        [Authorize(Policy = AppKitMcpPolicies.Read)]
        public async Task<CallToolResult> ListFaq(CancellationToken ct = default)
        {
            var items = await FaqQueries.AdminListAsync(db, ct);
            return ToolResults.Ok(items.Select(f => new
            {
                f.Id,
                f.Anchor,
                Published = f.IsPublished,
                Translations = f.Translations.Select(t => new { t.Locale, t.Question, t.Answer }),
                AdminUrl = McpLinks.AdminFaq(config, f.Id),
            }));
        }

        [McpServerTool(Name = "list_builds", Title = "List PC builds", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
        [Description("Lists the PC builds: id, slug, Norwegian title, price in NOK, availability (Available, Reserved or Sold), whether it is published, and the part names. Price and availability are read-only facts. Use get_build for the full parts list.")]
        [Authorize(Policy = AppKitMcpPolicies.Read)]
        public async Task<CallToolResult> ListBuilds(
            [Description("Include builds that are not published. Default true.")] bool includeUnpublished = true,
            CancellationToken ct = default)
        {
            var query = db.PcBuilds.AsNoTracking();
            if (!includeUnpublished) query = query.Where(b => b.Published);

            var builds = await query
                .OrderBy(b => b.SortOrder).ThenByDescending(b => b.BuiltOn).ThenByDescending(b => b.CreatedAt)
                .Select(b => new
                {
                    b.Id, b.Slug, b.PriceNok, b.Availability, b.Published,
                    Translations = b.Translations.OrderBy(t => t.Id).Select(t => new { t.Locale, t.Title }).ToList(),
                    Parts = b.Components.OrderBy(c => c.SortOrder).ThenBy(c => c.Id).Select(c => new
                    {
                        c.Name,
                        Manufacturer = c.ComponentPart == null || c.ComponentPart.Manufacturer == null ? null : c.ComponentPart.Manufacturer.Name,
                        Part = c.ComponentPart == null ? null : c.ComponentPart.Name,
                    }).ToList(),
                })
                .AsSingleQuery()
                .ToListAsync(ct);

            return ToolResults.Ok(builds.Select(b => new
            {
                b.Id,
                b.Slug,
                Title = (b.Translations.FirstOrDefault(t => t.Locale == Locales.Default) ?? b.Translations.FirstOrDefault())?.Title ?? b.Slug,
                b.PriceNok,
                Availability = b.Availability.ToString(),
                b.Published,
                Parts = b.Parts.Select(p => p.Name ?? string.Join(' ', new[] { p.Manufacturer, p.Part }.Where(s => !string.IsNullOrWhiteSpace(s)))).ToList(),
            }));
        }

        [McpServerTool(Name = "get_build", Title = "Get a PC build", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
        [Description("Gets one PC build with its translations and every part, with the part's category, condition and details. Price and availability are read-only facts.")]
        [Authorize(Policy = AppKitMcpPolicies.Read)]
        public async Task<CallToolResult> GetBuild([Description("The build id.")] int id, CancellationToken ct = default)
        {
            var build = await BuildQueries.FindWithGraphAsync(db, b => b.Id == id, ct);
            if (build == null) return ToolResults.Error($"No build with id {id}.");

            return ToolResults.Ok(new
            {
                build.Id,
                build.Slug,
                build.Published,
                Availability = build.Availability.ToString(),
                build.PriceNok,
                build.Category,
                BuildClass = BuildMapping.ClassRef(build, Locales.Default)?.Name,
                build.BuiltOn,
                build.SoldOn,
                PublicUrl = build.Published ? SiteLinks.Build(config, build.Slug) : null,
                Translations = build.Translations
                    .OrderBy(t => t.Locale == Locales.Default ? 0 : 1).ThenBy(t => t.Locale)
                    .Select(t => new { t.Locale, t.Title, t.Summary, t.Description }),
                Parts = build.Components.OrderBy(c => c.SortOrder).ThenBy(c => c.Id).Select(c =>
                {
                    var part = BuildMapping.ToComponentDto(c, Locales.Default);
                    return new { part.Name, Category = part.CategoryName, Condition = part.Condition?.Name, part.Details };
                }),
            });
        }

        [McpServerTool(Name = "list_catalog", Title = "List the parts catalog", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
        [Description("Lists the parts catalog: each category with its Norwegian name and its parts, with manufacturer and details.")]
        [Authorize(Policy = AppKitMcpPolicies.Read)]
        public async Task<CallToolResult> ListCatalog(CancellationToken ct = default)
        {
            var categories = await db.ComponentCategories.AsNoTracking()
                .Include(c => c.Translations)
                .OrderBy(c => c.SortOrder).ThenBy(c => c.Key)
                .ToListAsync(ct);
            var parts = (await db.ComponentParts.AsNoTracking()
                    .Include(p => p.Manufacturer)
                    .OrderBy(p => p.Manufacturer!.Name).ThenBy(p => p.Name)
                    .ToListAsync(ct))
                .ToLookup(p => p.CategoryId);

            return ToolResults.Ok(categories.Select(c => new
            {
                c.Id,
                c.Key,
                Name = BuildMapping.CategoryName(c, Locales.Default),
                Parts = parts[c.Id].Select(p => new { p.Id, Manufacturer = p.Manufacturer?.Name, p.Name, p.Details }),
            }));
        }

        [McpServerTool(Name = "list_conditions", Title = "List part conditions", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
        [Description("Lists the conditions a part can have, such as new or used, with the Norwegian and English names.")]
        [Authorize(Policy = AppKitMcpPolicies.Read)]
        public async Task<CallToolResult> ListConditions(CancellationToken ct = default)
        {
            var conditions = await db.ComponentConditions.AsNoTracking()
                .Include(c => c.Translations)
                .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
                .ToListAsync(ct);

            return ToolResults.Ok(conditions.Select(c => new
            {
                c.Id,
                c.Key,
                Name = c.Translations.FirstOrDefault(t => t.Locale == Locales.Default)?.Name ?? c.Key,
                NameEn = c.Translations.FirstOrDefault(t => t.Locale == "en")?.Name,
            }));
        }
    }
}
