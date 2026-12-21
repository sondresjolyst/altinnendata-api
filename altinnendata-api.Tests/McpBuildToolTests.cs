using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Mcp;
using altinnendata_api.Features.Suggestions;
using altinnendata_api.Models;
using altinnendata_api.Models.Shop;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The computer write tools through <c>/mcp</c> with real access tokens.</summary>
[Collection("postgres")]
public class McpBuildToolTests(McpToolHost host) : TestBase, IClassFixture<McpToolHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string NotDraft =
        "This computer is published or has been ordered. Use suggest_build_change, and the owner approves it in admin.";

    private const string NotAvailable = "A new draft is always available and unsold. Leave availability and soldOn out.";

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(t => t.Text));

    private static JsonElement Json(CallToolResult result)
    {
        Assert.True(result.IsError != true, "Tool error: " + Text(result));
        return JsonDocument.Parse(Text(result)).RootElement.Clone();
    }

    private static string Error(CallToolResult result)
    {
        Assert.True(result.IsError == true, "Expected a tool error, got: " + Text(result));
        return Text(result);
    }

    private async Task<CallToolResult> CallAsync(string tool, Dictionary<string, object?> args)
    {
        await using var client = await host.ClientAsync(host.WriteToken);
        return await client.CallToolAsync(tool, args, cancellationToken: Ct);
    }

    private static JsonElement Input(object value) => JsonSerializer.SerializeToElement(value);

    private async Task<string> NewImageAsync()
    {
        await using var db = host.NewDb();
        var image = new ContentImage { FileName = "a.png", ContentType = "image/png", StoredPath = $"{Guid.NewGuid():N}.png" };
        db.ContentImages.Add(image);
        await db.SaveChangesAsync(Ct);
        return image.Id;
    }

    private async Task<int> NewConditionAsync()
    {
        await using var db = host.NewDb();
        var condition = new ComponentCondition { Key = $"brukt-{Guid.NewGuid():N}" };
        db.ComponentConditions.Add(condition);
        await db.SaveChangesAsync(Ct);
        return condition.Id;
    }

    private static Order NewOrder(int? buildId) => new()
    {
        Reference = $"r-{Guid.NewGuid():N}"[..20], VippsReference = $"v-{Guid.NewGuid():N}"[..20],
        PublicToken = $"token-{Guid.NewGuid():N}",
        Status = OrderStatus.Pending, Locale = "no",
        BuyerName = "Ola Nordmann", BuyerEmail = "ola@example.com", BuyerPhone = "4791234567",
        DeliveryMethod = DeliveryMethod.Pickup, DeliveryLabel = "Henting",
        BuildTitle = "Gaming-PC", BuildSlug = "gaming-pc", BuildPriceInOre = 1_899_000, TotalInOre = 1_899_000,
        TermsAcceptedAt = DateTime.UtcNow, PcBuildId = buildId
    };

    /// <summary>An unpublished build with one part with a condition and one image, written straight to the database.</summary>
    private async Task<(int Id, int ConditionId, string ImageId)> SeedDraftAsync()
    {
        var conditionId = await NewConditionAsync();
        var imageId = await NewImageAsync();
        await using var db = host.NewDb();
        var build = new PcBuild
        {
            Slug = $"utkast-{Guid.NewGuid():N}",
            PriceNok = 10000,
            Translations = [new PcBuildTranslation { Locale = "no", Title = "Utkast-PC", Summary = "Kort" }],
            Components =
            [
                new PcBuildComponent
                {
                    Name = "Ryzen 7", ComponentConditionId = conditionId, SortOrder = 0,
                    Translations = [new PcBuildComponentTranslation { Locale = "en", Name = "Ryzen 7 en" }]
                }
            ],
            Images = [new PcBuildImage { ContentImageId = imageId, SortOrder = 0 }],
        };
        db.PcBuilds.Add(build);
        await db.SaveChangesAsync(Ct);
        return (build.Id, conditionId, imageId);
    }

    private async Task<PcBuild> BuildAsync(int id)
    {
        await using var db = host.NewDb();
        return await db.PcBuilds.AsNoTracking()
            .Include(b => b.Translations)
            .Include(b => b.Components).ThenInclude(c => c.Translations)
            .Include(b => b.Images)
            .AsSplitQuery()
            .SingleAsync(b => b.Id == id, Ct);
    }

    private async Task<List<ContentVersion>> VersionsAsync(int id)
    {
        await using var db = host.NewDb();
        return await db.ContentVersions.Where(v => v.EntityType == ContentEntityTypes.Build && v.EntityId == id)
            .OrderBy(v => v.Number).ToListAsync(Ct);
    }

    private async Task<string> UpdatedAtAsync(int id) =>
        Json(await CallAsync("get_build", new() { ["id"] = id })).GetProperty("updatedAt").GetString()!;

    private async Task<int> BuildCountAsync()
    {
        await using var db = host.NewDb();
        return await db.PcBuilds.CountAsync(Ct);
    }

    [Fact]
    public async Task Create_saves_an_unpublished_draft_even_when_published_is_sent_and_records_the_mcp_source()
    {
        var conditionId = await NewConditionAsync();
        var result = Json(await CallAsync("create_build_draft", new()
        {
            ["build"] = Input(new
            {
                published = true,
                priceNok = 14990,
                category = "gaming",
                translations = new[]
                {
                    new { locale = "no", title = "Ny spill-PC", summary = "Rask", description = "Norsk tekst" },
                    new { locale = "en", title = "New gaming PC", summary = "Fast", description = "English text" },
                },
                components = new[] { new { name = "Ryzen 5", componentConditionId = conditionId, sortOrder = 0 } },
                images = new[] { new { url = "https://images.test/create/ok.png" } },
            }),
        }));

        var id = result.GetProperty("id").GetInt32();
        Assert.Empty(result.GetProperty("imageFailures").EnumerateArray());
        Assert.Equal($"{McpToolHost.SiteBase}/no/admin/builds?edit={id}", result.GetProperty("adminUrl").GetString());
        Assert.False(string.IsNullOrEmpty(result.GetProperty("updatedAt").GetString()));

        var build = await BuildAsync(id);
        Assert.False(build.Published);
        Assert.Equal(BuildAvailability.Available, build.Availability);
        Assert.Equal(14990, build.PriceNok);
        Assert.Equal(2, build.Translations.Count);
        Assert.Equal(conditionId, Assert.Single(build.Components).ComponentConditionId);
        Assert.Single(build.Images);

        var version = Assert.Single(await VersionsAsync(id));
        Assert.Equal((ContentActions.Create, ContentSources.Mcp, "Claude", host.AdminId),
            (version.Action, version.Source, version.ClientName, version.UserId));
    }

    [Fact]
    public async Task Update_of_a_draft_with_a_partial_input_keeps_omitted_parts_and_photos()
    {
        var (id, conditionId, imageId) = await SeedDraftAsync();

        var result = Json(await CallAsync("update_build_draft", new()
        {
            ["id"] = id,
            ["updatedAt"] = await UpdatedAtAsync(id),
            ["build"] = Input(new { priceNok = 12500, published = true }),
        }));
        Assert.Equal(id, result.GetProperty("id").GetInt32());

        var build = await BuildAsync(id);
        Assert.Equal(12500, build.PriceNok);
        Assert.False(build.Published);
        Assert.Equal("Utkast-PC", Assert.Single(build.Translations).Title);
        var part = Assert.Single(build.Components);
        Assert.Equal(("Ryzen 7", conditionId), (part.Name, part.ComponentConditionId));
        Assert.Equal("Ryzen 7 en", Assert.Single(part.Translations).Name);
        Assert.Equal([imageId], build.Images.Select(i => i.ContentImageId));

        var version = Assert.Single(await VersionsAsync(id));
        Assert.Equal((ContentSources.Mcp, "Claude"), (version.Source, version.ClientName));
    }

    [Fact]
    public async Task Update_replaces_images_in_the_given_order_with_existing_ids_and_new_urls()
    {
        var (id, _, imageId) = await SeedDraftAsync();
        var other = await NewImageAsync();

        Json(await CallAsync("update_build_draft", new()
        {
            ["id"] = id,
            ["updatedAt"] = await UpdatedAtAsync(id),
            ["build"] = Input(new
            {
                images = new object[] { new { id = other }, new { url = "https://images.test/order/ok.png" }, new { id = imageId } },
            }),
        }));

        var build = await BuildAsync(id);
        var ids = build.Images.OrderBy(i => i.SortOrder).Select(i => i.ContentImageId).ToList();
        Assert.Equal(3, ids.Count);
        Assert.Equal(other, ids[0]);
        Assert.Equal(imageId, ids[2]);
    }

    [Theory]
    [InlineData("published")]
    [InlineData("held")]
    [InlineData("soldOn")]
    [InlineData("sold")]
    [InlineData("ordered")]
    public async Task Update_of_a_build_that_is_not_a_draft_is_refused_and_writes_nothing(string state)
    {
        var (id, _, imageId) = await SeedDraftAsync();
        await using (var db = host.NewDb())
        {
            var build = await db.PcBuilds.SingleAsync(b => b.Id == id, Ct);
            var order = NewOrder(state == "ordered" ? id : null);
            db.Orders.Add(order);
            await db.SaveChangesAsync(Ct);
            switch (state)
            {
                case "published": build.Published = true; break;
                case "held": build.HeldByOrderId = order.Id; break;
                case "soldOn": build.SoldOn = new DateOnly(2026, 1, 2); break;
                case "sold": build.Availability = BuildAvailability.Sold; break;
            }
            build.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(Ct);
        }
        var before = await BuildAsync(id);
        var url = $"https://images.test/refused-{state}-{Guid.NewGuid():N}/ok.png";

        var error = Error(await CallAsync("update_build_draft", new()
        {
            ["id"] = id,
            ["updatedAt"] = await UpdatedAtAsync(id),
            ["build"] = Input(new { priceNok = 1, images = new[] { new { url } } }),
        }));

        Assert.Equal(NotDraft, error);
        var after = await BuildAsync(id);
        Assert.Equal((10000, before.UpdatedAt), (after.PriceNok, after.UpdatedAt));
        Assert.Equal([imageId], after.Images.Select(i => i.ContentImageId));
        Assert.Empty(await VersionsAsync(id));
        lock (host.ImageRequests) Assert.DoesNotContain(host.ImageRequests, u => u.AbsoluteUri == url);
    }

    [Fact]
    public async Task Update_without_updated_at_is_a_tool_error()
    {
        var (id, _, _) = await SeedDraftAsync();

        var error = Error(await CallAsync("update_build_draft", new()
        {
            ["id"] = id,
            ["build"] = Input(new { priceNok = 1 }),
        }));

        Assert.Contains("updatedAt", error);
        Assert.Equal(10000, (await BuildAsync(id)).PriceNok);
    }

    [Fact]
    public async Task Update_with_a_stale_updated_at_returns_the_changed_message()
    {
        var (id, _, _) = await SeedDraftAsync();
        var read = await UpdatedAtAsync(id);
        await using (var db = host.NewDb())
        {
            var build = await db.PcBuilds.SingleAsync(b => b.Id == id, Ct);
            build.UpdatedAt = DateTime.UtcNow.AddSeconds(5);
            await db.SaveChangesAsync(Ct);
        }

        var error = Error(await CallAsync("update_build_draft", new()
        {
            ["id"] = id,
            ["updatedAt"] = read,
            ["build"] = Input(new { priceNok = 1 }),
        }));

        Assert.Equal(ToolErrors.Changed, error);
        Assert.Equal(10000, (await BuildAsync(id)).PriceNok);
        Assert.Empty(await VersionsAsync(id));
    }

    [Fact]
    public async Task Update_of_a_missing_build_says_so()
    {
        var error = Error(await CallAsync("update_build_draft", new()
        {
            ["id"] = int.MaxValue,
            ["updatedAt"] = "2026-01-01T00:00:00.000Z",
            ["build"] = Input(new { priceNok = 1 }),
        }));

        Assert.Equal($"No build with id {int.MaxValue}.", error);
    }

    [Fact]
    public async Task Failed_image_urls_are_left_out_and_listed()
    {
        var result = Json(await CallAsync("create_build_draft", new()
        {
            ["build"] = Input(new
            {
                translations = new[] { new { locale = "no", title = "Med bilder" } },
                images = new[]
                {
                    new { url = "https://images.test/failed/ok.png" },
                    new { url = "https://images.test/failed/missing.png" },
                },
            }),
        }));

        var failure = Assert.Single(result.GetProperty("imageFailures").EnumerateArray()).GetString()!;
        Assert.Contains("https://images.test/failed/missing.png", failure);
        Assert.EndsWith("The image was left out.", failure);
        Assert.Single((await BuildAsync(result.GetProperty("id").GetInt32())).Images);
    }

    [Fact]
    public async Task An_unknown_condition_or_class_id_returns_the_validation_message_and_saves_nothing()
    {
        var before = await BuildCountAsync();

        var condition = Error(await CallAsync("create_build_draft", new()
        {
            ["build"] = Input(new
            {
                translations = new[] { new { locale = "no", title = "Ukjent tilstand" } },
                components = new[] { new { name = "Ryzen 5", componentConditionId = int.MaxValue, sortOrder = 0 } },
            }),
        }));
        var buildClass = Error(await CallAsync("create_build_draft", new()
        {
            ["build"] = Input(new
            {
                buildClassId = int.MaxValue,
                translations = new[] { new { locale = "no", title = "Ukjent klasse" } },
            }),
        }));

        Assert.Equal("That component condition does not exist.", condition);
        Assert.Equal("That build class does not exist.", buildClass);
        Assert.Equal(before, await BuildCountAsync());
    }

    [Fact]
    public async Task An_unknown_image_id_is_refused_before_anything_is_saved()
    {
        var before = await BuildCountAsync();

        var error = Error(await CallAsync("create_build_draft", new()
        {
            ["build"] = Input(new
            {
                translations = new[] { new { locale = "no", title = "Ukjent bilde" } },
                images = new[] { new { id = "no-such-image" } },
            }),
        }));

        Assert.Contains("no-such-image", error);
        Assert.Equal(before, await BuildCountAsync());
    }

    [Fact]
    public async Task A_null_image_is_a_validation_error()
    {
        var before = await BuildCountAsync();

        var error = Error(await CallAsync("create_build_draft", new()
        {
            ["build"] = JsonDocument.Parse("""{"translations":[{"locale":"no","title":"Null"}],"images":[null]}""").RootElement.Clone(),
        }));

        Assert.StartsWith("Nothing was saved.", error);
        Assert.Equal(before, await BuildCountAsync());
    }

    [Fact]
    public async Task Create_refuses_a_sold_availability()
    {
        var before = await BuildCountAsync();

        var error = Error(await CallAsync("create_build_draft", new()
        {
            ["build"] = Input(new { availability = "sold", translations = new[] { new { locale = "no", title = "Solgt" } } }),
        }));

        Assert.Equal(NotAvailable, error);
        Assert.Equal(before, await BuildCountAsync());
    }

    [Theory]
    [InlineData("2")]
    [InlineData("0,2")]
    [InlineData("Reserved")]
    public async Task Create_refuses_any_availability_but_available(string availability)
    {
        var before = await BuildCountAsync();

        var error = Error(await CallAsync("create_build_draft", new()
        {
            ["build"] = Input(new { availability, translations = new[] { new { locale = "no", title = "Ikke ledig" } } }),
        }));

        Assert.Equal(NotAvailable, error);
        Assert.Equal(before, await BuildCountAsync());
    }

    [Fact]
    public async Task Create_accepts_available_by_name()
    {
        var result = Json(await CallAsync("create_build_draft", new()
        {
            ["build"] = Input(new { availability = "available", translations = new[] { new { locale = "no", title = "Ledig" } } }),
        }));

        Assert.Equal(BuildAvailability.Available, (await BuildAsync(result.GetProperty("id").GetInt32())).Availability);
    }

    [Fact]
    public async Task Create_refuses_a_sold_date()
    {
        var before = await BuildCountAsync();

        var error = Error(await CallAsync("create_build_draft", new()
        {
            ["build"] = Input(new { soldOn = "2026-01-02", translations = new[] { new { locale = "no", title = "Solgt" } } }),
        }));

        Assert.Equal(NotAvailable, error);
        Assert.Equal(before, await BuildCountAsync());
    }

    [Fact]
    public async Task Create_without_a_translation_returns_the_validation_message()
    {
        var error = Error(await CallAsync("create_build_draft", new() { ["build"] = Input(new { priceNok = 1 }) }));

        Assert.StartsWith("Nothing was saved.", error);
        Assert.Contains("translation", error, StringComparison.OrdinalIgnoreCase);
    }

    private const string DraftSuggestion = "This computer is a draft. Use update_build_draft.";

    /// <summary>A published build, written straight to the database.</summary>
    private async Task<(int Id, int ConditionId, string ImageId)> SeedPublishedAsync()
    {
        var seeded = await SeedDraftAsync();
        await using var db = host.NewDb();
        var build = await db.PcBuilds.SingleAsync(b => b.Id == seeded.Id, Ct);
        build.Published = true;
        build.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(Ct);
        return seeded;
    }

    private async Task<List<ContentSuggestion>> SuggestionsAsync(int buildId)
    {
        await using var db = host.NewDb();
        return await db.ContentSuggestions.AsNoTracking().Include(s => s.Images)
            .Where(s => s.EntityType == ContentEntityTypes.Build && s.EntityId == buildId).OrderBy(s => s.Id).ToListAsync(Ct);
    }

    private async Task<CallToolResult> SuggestAsync(int id, object build, string? reason = "Riktig pris", string? updatedAt = null)
    {
        var args = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["updatedAt"] = updatedAt ?? await UpdatedAtAsync(id),
            ["build"] = Input(build),
        };
        if (reason != null) args["reason"] = reason;
        return await CallAsync("suggest_build_change", args);
    }

    [Fact]
    public async Task Suggest_on_a_published_build_stores_a_pending_suggestion_and_changes_nothing()
    {
        var (id, conditionId, imageId) = await SeedPublishedAsync();
        var before = await BuildAsync(id);

        var result = Json(await SuggestAsync(id, new { priceNok = 9500, published = false }, "Prisen er satt ned"));

        var suggestion = Assert.Single(await SuggestionsAsync(id));
        Assert.Equal(suggestion.Id, result.GetProperty("id").GetInt32());
        Assert.Equal("pending", result.GetProperty("status").GetString());
        Assert.Equal(("pending", "Prisen er satt ned", "Claude", host.AdminId),
            (suggestion.Status, suggestion.Reason, suggestion.ClientName, suggestion.CreatedByUserId));
        Assert.Equal(before.UpdatedAt.Ticks / TimeSpan.TicksPerMillisecond, suggestion.BaseUpdatedAt.Ticks / TimeSpan.TicksPerMillisecond);
        Assert.Null(suggestion.DecidedAt);

        var snapshot = JsonSerializer.Deserialize<BuildSnapshot>(suggestion.Snapshot, ContentVersionService.SnapshotOptions)!;
        Assert.Equal(9500, snapshot.PriceNok);
        Assert.False(snapshot.Published);
        Assert.Equal("Utkast-PC", Assert.Single(snapshot.Translations).Title);
        Assert.Equal(conditionId, Assert.Single(snapshot.Components).ComponentConditionId);
        Assert.Equal([imageId], snapshot.ImageIds);
        Assert.Equal([imageId], suggestion.Images.Select(i => i.ContentImageId));
        // The build it was made against, so approval applies only the price and the publish state.
        var baseline = JsonSerializer.Deserialize<BuildSnapshot>(suggestion.BaseSnapshot!, ContentVersionService.SnapshotOptions)!;
        Assert.Equal((10000, true), (baseline.PriceNok, baseline.Published));
        Assert.Equal(["priceNok", "published"], BuildSnapshotFields.Changed(baseline, snapshot));

        var after = await BuildAsync(id);
        Assert.Equal((10000, true, before.UpdatedAt), (after.PriceNok, after.Published, after.UpdatedAt));
        Assert.Empty(await VersionsAsync(id));

        var detail = Json(await CallAsync("get_build", new() { ["id"] = id }));
        Assert.Equal(1, detail.GetProperty("pendingSuggestions").GetInt32());
    }

    [Fact]
    public async Task Suggest_takes_an_upper_case_locale_as_the_stored_one()
    {
        var (id, _, _) = await SeedPublishedAsync();

        // The values already in place, under another case: nothing to suggest.
        Assert.Equal(BuildWriteTools.NothingChanged,
            Error(await SuggestAsync(id, new { translations = new[] { new { locale = "NO", title = "Utkast-PC", summary = "Kort" } } })));

        Json(await SuggestAsync(id, new { translations = new[] { new { locale = "NO", title = "Ny tittel", summary = "Kort" } } }));
        var suggestion = Assert.Single(await SuggestionsAsync(id));
        await using (var db = host.NewDb())
        {
            var service = CreateSuggestionService(db);
            var detail = (await service.GetAsync(suggestion.Id, Ct))!;
            var translation = Assert.Single(Assert.IsType<BuildAdminDto>(detail.Proposed).Translations);
            Assert.Equal(("no", "Ny tittel"), (translation.Locale, translation.Title));

            // The owner sets the same title by hand, so the suggestion has nothing left to do.
            var build = await db.PcBuilds.Include(b => b.Translations).SingleAsync(b => b.Id == id, Ct);
            build.Translations.Single().Title = "Ny tittel";
            build.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(Ct);
            db.ChangeTracker.Clear();
            await service.MarkStaleAsync(ContentEntityTypes.Build, id, Ct);
        }

        var after = Assert.Single(await SuggestionsAsync(id));
        Assert.Equal((ContentSuggestionStatus.Outdated, ContentSuggestionOutdatedReason.Changed), (after.Status, after.OutdatedReason));
    }

    [Fact]
    public async Task Suggest_on_a_draft_points_at_update_build_draft()
    {
        var (id, _, _) = await SeedDraftAsync();

        Assert.Equal(DraftSuggestion, Error(await SuggestAsync(id, new { priceNok = 1 })));
        Assert.Empty(await SuggestionsAsync(id));
    }

    [Fact]
    public async Task Suggest_on_a_held_build_returns_the_checkout_refusal()
    {
        var (id, _, _) = await SeedPublishedAsync();
        await using (var db = host.NewDb())
        {
            var order = NewOrder(id);
            db.Orders.Add(order);
            await db.SaveChangesAsync(Ct);
            var build = await db.PcBuilds.SingleAsync(b => b.Id == id, Ct);
            build.HeldByOrderId = order.Id;
            build.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(BuildService.HeldMessage, Error(await SuggestAsync(id, new { priceNok = 1 })));
        Assert.Empty(await SuggestionsAsync(id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("long")]
    public async Task Suggest_without_a_reason_or_with_a_too_long_one_is_a_tool_error(string? reason)
    {
        var (id, _, _) = await SeedPublishedAsync();
        if (reason == "long") reason = new string('a', 1001);

        var error = Error(await SuggestAsync(id, new { priceNok = 1 }, reason));

        Assert.Contains("reason", error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await SuggestionsAsync(id));
    }

    [Fact]
    public async Task Suggest_with_a_stale_updated_at_is_refused()
    {
        var (id, _, _) = await SeedPublishedAsync();
        var read = await UpdatedAtAsync(id);
        await using (var db = host.NewDb())
        {
            var build = await db.PcBuilds.SingleAsync(b => b.Id == id, Ct);
            build.UpdatedAt = DateTime.UtcNow.AddSeconds(5);
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(ToolErrors.Changed, Error(await SuggestAsync(id, new { priceNok = 1 }, updatedAt: read)));
        Assert.Empty(await SuggestionsAsync(id));
    }

    [Fact]
    public async Task Suggest_on_a_build_with_10_pending_suggestions_is_refused_before_any_download()
    {
        var (id, _, _) = await SeedPublishedAsync();
        await using (var db = host.NewDb())
        {
            var updatedAt = (await db.PcBuilds.AsNoTracking().SingleAsync(b => b.Id == id, Ct)).UpdatedAt;
            for (var i = 0; i < 10; i++)
                db.ContentSuggestions.Add(new ContentSuggestion
                {
                    EntityType = ContentEntityTypes.Build, EntityId = id, BaseUpdatedAt = updatedAt, Snapshot = "{}", Reason = $"Forslag {i}", ClientName = "Claude"
                });
            db.ContentSuggestions.Add(new ContentSuggestion
            {
                EntityType = ContentEntityTypes.Build, EntityId = id, BaseUpdatedAt = updatedAt, Snapshot = "{}", Reason = "Avvist", ClientName = "Claude",
                Status = ContentSuggestionStatus.Rejected, DecidedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync(Ct);
        }
        var url = $"https://images.test/full-{Guid.NewGuid():N}/ok.png";

        var error = Error(await SuggestAsync(id, new { priceNok = 1, images = new[] { new { url } } }));

        Assert.Equal("This computer already has 10 suggestions waiting for the owner. Wait until the owner has handled them.", error);
        Assert.Equal(11, (await SuggestionsAsync(id)).Count);
        lock (host.ImageRequests) Assert.DoesNotContain(host.ImageRequests, u => u.AbsoluteUri == url);
    }

    [Fact]
    public async Task Suggest_does_not_count_suggestions_the_build_has_changed_since()
    {
        var (id, _, _) = await SeedPublishedAsync();
        await using (var db = host.NewDb())
        {
            var updatedAt = (await db.PcBuilds.AsNoTracking().SingleAsync(b => b.Id == id, Ct)).UpdatedAt;
            for (var i = 0; i < 10; i++)
                db.ContentSuggestions.Add(new ContentSuggestion
                {
                    EntityType = ContentEntityTypes.Build, EntityId = id, BaseUpdatedAt = updatedAt.AddSeconds(-5), Snapshot = "{}", Reason = $"Forslag {i}", ClientName = "Claude"
                });
            await db.SaveChangesAsync(Ct);
        }

        Json(await SuggestAsync(id, new { priceNok = 1 }));

        var suggestions = await SuggestionsAsync(id);
        Assert.Equal(10, suggestions.Count(s => s.Status == ContentSuggestionStatus.Outdated && s.OutdatedReason == ContentSuggestionOutdatedReason.Changed));
        Assert.Equal("Riktig pris", Assert.Single(suggestions, s => s.Status == ContentSuggestionStatus.Pending).Reason);
    }

    [Fact]
    public async Task Suggest_that_changes_nothing_is_refused()
    {
        var (id, _, imageId) = await SeedPublishedAsync();

        Assert.Equal(BuildWriteTools.NothingChanged, Error(await SuggestAsync(id, new { priceNok = 10000, images = new[] { new { id = imageId } } })));
        Assert.Empty(await SuggestionsAsync(id));
    }

    [Fact]
    public async Task Suggest_that_changes_nothing_lists_the_images_that_failed()
    {
        var (id, _, imageId) = await SeedPublishedAsync();
        const string missing = "https://images.test/failed/missing.png";

        var error = Error(await SuggestAsync(id, new { images = new object[] { new { id = imageId }, new { url = missing } } }));

        Assert.StartsWith(BuildWriteTools.NothingChanged, error);
        Assert.Contains(missing, error);
        Assert.Contains("The image was left out.", error);
        Assert.Empty(await SuggestionsAsync(id));
    }

    [Fact]
    public async Task List_suggestions_shows_a_build_suggestion_whose_field_the_build_has_changed_since_as_outdated()
    {
        var (id, _, _) = await SeedPublishedAsync();
        Json(await SuggestAsync(id, new { priceNok = 1 }));
        await using (var db = host.NewDb())
        {
            var build = await db.PcBuilds.SingleAsync(b => b.Id == id, Ct);
            build.PriceNok = 12000;
            build.UpdatedAt = DateTime.UtcNow.AddSeconds(5);
            await db.SaveChangesAsync(Ct);
        }

        await using var client = await host.ClientAsync(host.ReadToken);
        var item = Assert.Single(Json(await client.CallToolAsync("list_suggestions",
            new Dictionary<string, object?> { ["type"] = "build", ["id"] = id }, cancellationToken: Ct)).GetProperty("items").EnumerateArray());

        Assert.Equal(("outdated", "changed"), (item.GetProperty("status").GetString(), item.GetProperty("outdatedReason").GetString()));
    }

    [Fact]
    public async Task Suggest_that_fails_build_validation_returns_the_message_stores_nothing_and_drops_imported_images()
    {
        var (id, _, _) = await SeedPublishedAsync();
        int images;
        await using (var db = host.NewDb()) images = await db.ContentImages.CountAsync(Ct);
        var url = $"https://images.test/suggest-{Guid.NewGuid():N}/ok.png";

        var error = Error(await SuggestAsync(id, new { finnUrl = "https://example.com/ad", images = new[] { new { url } } }));

        Assert.StartsWith("Nothing was saved.", error);
        Assert.Contains("finn.no", error);
        Assert.Empty(await SuggestionsAsync(id));
        lock (host.ImageRequests) Assert.Contains(host.ImageRequests, u => u.AbsoluteUri == url);
        await using (var db = host.NewDb()) Assert.Equal(images, await db.ContentImages.CountAsync(Ct));
    }

    [Fact]
    public async Task List_suggestions_returns_newest_first_in_pages_with_a_read_token()
    {
        var (id, _, _) = await SeedPublishedAsync();
        Json(await SuggestAsync(id, new { priceNok = 1 }, "Første"));
        Json(await SuggestAsync(id, new { priceNok = 2 }, "Andre"));
        await using (var db = host.NewDb())
        {
            var first = await db.ContentSuggestions.Where(s => s.EntityId == id).OrderBy(s => s.Id).FirstAsync(Ct);
            first.Status = ContentSuggestionStatus.Outdated;
            first.OutdatedReason = ContentSuggestionOutdatedReason.Changed;
            await db.SaveChangesAsync(Ct);
        }

        await using var client = await host.ClientAsync(host.ReadToken);
        var page = Json(await client.CallToolAsync("list_suggestions",
            new Dictionary<string, object?> { ["type"] = "build", ["id"] = id, ["limit"] = 1 }, cancellationToken: Ct));

        Assert.Equal(2, page.GetProperty("total").GetInt32());
        var newest = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(("Andre", "pending", "build", id, "Utkast-PC"),
            (newest.GetProperty("reason").GetString(), newest.GetProperty("status").GetString(),
                newest.GetProperty("entityType").GetString(), newest.GetProperty("entityId").GetInt32(), newest.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrEmpty(newest.GetProperty("createdAt").GetString()));
        Assert.Equal(JsonValueKind.Null, newest.GetProperty("outdatedReason").ValueKind);

        var older = Assert.Single(Json(await client.CallToolAsync("list_suggestions",
            new Dictionary<string, object?> { ["type"] = "build", ["id"] = id, ["limit"] = 1, ["offset"] = 1 }, cancellationToken: Ct))
            .GetProperty("items").EnumerateArray());
        Assert.Equal(("Første", "outdated", "changed"),
            (older.GetProperty("reason").GetString(), older.GetProperty("status").GetString(), older.GetProperty("outdatedReason").GetString()));

        Assert.Equal(1, Json(await client.CallToolAsync("get_build", new Dictionary<string, object?> { ["id"] = id }, cancellationToken: Ct))
            .GetProperty("pendingSuggestions").GetInt32());
        Assert.Empty(Json(await client.CallToolAsync("list_suggestions",
            new Dictionary<string, object?> { ["type"] = "faq", ["id"] = id }, cancellationToken: Ct)).GetProperty("items").EnumerateArray());
        Assert.Equal(SuggestionService.UnknownTypeMessage, Error(await client.CallToolAsync("list_suggestions",
            new Dictionary<string, object?> { ["type"] = "page" }, cancellationToken: Ct)));
    }

    [Fact]
    public async Task Repeated_image_ids_and_urls_are_kept_once_in_first_seen_order()
    {
        var (id, _, imageId) = await SeedDraftAsync();
        var other = await NewImageAsync();
        var url = $"https://images.test/dedupe-{Guid.NewGuid():N}/ok.png";

        Json(await CallAsync("update_build_draft", new()
        {
            ["id"] = id,
            ["updatedAt"] = await UpdatedAtAsync(id),
            ["build"] = Input(new
            {
                images = new object[] { new { id = other }, new { url }, new { id = imageId }, new { id = other }, new { url } },
            }),
        }));

        var ids = (await BuildAsync(id)).Images.OrderBy(i => i.SortOrder).Select(i => i.ContentImageId).ToList();
        Assert.Equal(3, ids.Count);
        Assert.Equal(other, ids[0]);
        Assert.Equal(imageId, ids[2]);
    }

    [Fact]
    public async Task Suggest_putting_a_build_on_sale_with_a_part_without_condition_is_refused()
    {
        var (id, _, _) = await SeedPublishedAsync();

        var error = Error(await SuggestAsync(id, new
        {
            published = true,
            priceNok = 9000,
            availability = "Available",
            components = new[] { new { name = "Ryzen 5", sortOrder = 0 } },
        }));

        Assert.StartsWith("Nothing was saved.", error);
        Assert.Contains(BuildValidator<CreateBuildDto>.ConditionRequiredMessage, error);
        Assert.Empty(await SuggestionsAsync(id));
    }

    [Theory]
    [InlineData("part", "That catalog part does not exist. Use a componentPartId from list_catalog.")]
    [InlineData("category", "That part category does not exist. Use a category id from list_catalog.")]
    public async Task Suggest_naming_a_missing_catalog_part_or_category_is_refused(string kind, string message)
    {
        var (id, conditionId, _) = await SeedPublishedAsync();
        object part = kind == "part"
            ? new { componentPartId = int.MaxValue, componentConditionId = conditionId, sortOrder = 0 }
            : new { name = "Ryzen 5", componentCategoryId = int.MaxValue, componentConditionId = conditionId, sortOrder = 0 };

        var error = Error(await SuggestAsync(id, new { components = new[] { part } }));

        Assert.Equal(message, error);
        Assert.Empty(await SuggestionsAsync(id));
    }
}
