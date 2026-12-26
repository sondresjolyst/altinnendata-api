using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Models;
using altinnendata_api.Models.Shop;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The build service: every save records a version, the concurrency check, validation, restore and the MCP draft rule.</summary>
[Collection("postgres")]
public class BuildServiceTests(PostgresDatabase postgres) : TestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ChangeSource Admin = ChangeSource.Admin("admin-1");
    private static readonly ChangeSource Claude = ChangeSource.Mcp("admin-1", "Claude");

    private static CreateBuildDto Input(string title = "Gaming-PC", int? price = 18990, bool published = false,
        string availability = "Available", int? conditionId = null, params string[] imageIds) => new()
    {
        Category = "gaming",
        Availability = availability,
        PriceNok = price,
        Published = published,
        Translations = [new BuildTranslationInput { Locale = "no", Title = title, Summary = "Rask", Description = "Norsk" }],
        Components = [new BuildComponentInput { Name = "Ryzen 7", ComponentConditionId = conditionId, SortOrder = 0 }],
        ImageIds = [.. imageIds]
    };

    private static T Ok<T>(ServiceResult<T> result)
    {
        Assert.True(result.Succeeded, $"Expected success, got conflict={result.Conflict} error={result.Error} notFound={result.NotFound} refused={result.PublishedRefused} errors={string.Join(",", result.ValidationErrors?.Keys ?? [])}");
        return result.Value!;
    }

    private static async Task<string> NewImageAsync(ApplicationDbContext db)
    {
        var image = new ContentImage { FileName = "a.png", ContentType = "image/png", StoredPath = $"{Guid.NewGuid():N}.png" };
        db.ContentImages.Add(image);
        await db.SaveChangesAsync(Ct);
        return image.Id;
    }

    private static async Task<int> NewConditionAsync(ApplicationDbContext db)
    {
        var condition = new ComponentCondition { Key = $"brukt-{Guid.NewGuid():N}" };
        db.ComponentConditions.Add(condition);
        await db.SaveChangesAsync(Ct);
        return condition.Id;
    }

    private async Task<List<ContentVersion>> VersionsOf(ApplicationDbContext db, int id)
    {
        await using var read = postgres.NewContextOn(db);
        return await read.ContentVersions.Include(v => v.Images)
            .Where(v => v.EntityType == ContentEntityTypes.Build && v.EntityId == id)
            .OrderBy(v => v.Number).ToListAsync(Ct);
    }

    private static BuildSnapshot SnapshotOf(ContentVersion version) =>
        JsonSerializer.Deserialize<BuildSnapshot>(version.Snapshot, ContentVersionService.SnapshotOptions)!;

    private async Task<PcBuild> ReloadAsync(ApplicationDbContext db, int id)
    {
        await using var read = postgres.NewContextOn(db);
        return await read.PcBuilds.AsNoTracking()
            .Include(b => b.Translations).Include(b => b.Components).Include(b => b.Images)
            .SingleAsync(b => b.Id == id, Ct);
    }

    private static Order NewOrder(int buildId) => new()
    {
        Reference = $"r-{Guid.NewGuid():N}"[..20], VippsReference = $"v-{Guid.NewGuid():N}"[..20],
        PublicToken = $"token-{Guid.NewGuid():N}",
        Status = OrderStatus.Pending, Locale = "no",
        BuyerName = "Ola Nordmann", BuyerEmail = "ola@example.com", BuyerPhone = "4791234567",
        DeliveryMethod = DeliveryMethod.Pickup, DeliveryLabel = "Henting",
        BuildTitle = "Gaming-PC", BuildSlug = "gaming-pc", BuildPriceInOre = 1_899_000, TotalInOre = 1_899_000,
        TermsAcceptedAt = DateTime.UtcNow, PcBuildId = buildId
    };

    [Fact]
    public async Task Create_records_version_1_with_the_new_build()
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);

        var created = Ok(await CreateBuildService(db).CreateAsync(Input(imageIds: image), Admin, Ct));

        var version = Assert.Single(await VersionsOf(db, created.Id));
        Assert.Equal((1, ContentActions.Create, ContentSources.Admin, "admin-1"), (version.Number, version.Action, version.Source, version.UserId));
        Assert.Equal([image], version.Images.Select(i => i.ContentImageId));
        var snapshot = SnapshotOf(version);
        Assert.Equal("Gaming-PC", snapshot.Translations.Single().Title);
        Assert.Equal(18990, snapshot.PriceNok);
        Assert.Equal([image], snapshot.ImageIds);
        Assert.Equal("Ryzen 7", snapshot.Components.Single().Name);
    }

    [Fact]
    public async Task Update_records_version_2_holding_the_build_before_the_change()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateBuildService(db);
        var created = Ok(await service.CreateAsync(Input(title: "Gammel"), Admin, Ct));

        var updated = Ok(await service.UpdateAsync(created.Id, _ => Input(title: "Ny", price: 15000), created.UpdatedAt,
            Admin, BuildWriteRule.Any, null, Ct));

        Assert.Equal("Ny", updated.Translations.Single().Title);
        Assert.Equal("ny", updated.Slug);
        var versions = await VersionsOf(db, created.Id);
        Assert.Equal([1, 2], versions.Select(v => v.Number));
        Assert.Equal(ContentActions.Update, versions[1].Action);
        Assert.Equal(("Gammel", 18990), (SnapshotOf(versions[1]).Translations.Single().Title, SnapshotOf(versions[1]).PriceNok));
        Assert.Contains("tittel", versions[1].Summary);
        Assert.Contains("pris", versions[1].Summary);
    }

    [Fact]
    public async Task Create_of_a_build_deleted_right_after_its_commit_still_answers_with_it()
    {
        await using var db = await postgres.NewContextAsync();
        await using var creating = AfterCommit.On(db, async () =>
        {
            await using var deleting = postgres.NewContextOn(db);
            var id = await deleting.PcBuilds.MaxAsync(b => b.Id, Ct);
            Assert.True((await CreateBuildService(deleting).DeleteAsync(id, Admin, Ct)).Succeeded);
        });

        var created = Ok(await CreateBuildService(creating).CreateAsync(Input(), Admin, Ct));

        Assert.Equal("Gaming-PC", created.Translations[0].Title);
        Assert.False(await db.PcBuilds.AnyAsync(b => b.Id == created.Id, Ct));
    }

    [Fact]
    public async Task Update_of_a_build_deleted_right_after_its_commit_is_not_found()
    {
        await using var db = await postgres.NewContextAsync();
        var created = Ok(await CreateBuildService(db).CreateAsync(Input(), Admin, Ct));
        await using var updating = AfterCommit.On(db, async () =>
        {
            await using var deleting = postgres.NewContextOn(db);
            Assert.True((await CreateBuildService(deleting).DeleteAsync(created.Id, Admin, Ct)).Succeeded);
        });

        var result = await CreateBuildService(updating).UpdateAsync(created.Id, _ => Input(title: "Ny"), created.UpdatedAt,
            Admin, BuildWriteRule.Any, null, Ct);

        Assert.True(result.NotFound);
    }

    [Fact]
    public async Task Update_uses_the_given_summary()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateBuildService(db);
        var created = Ok(await service.CreateAsync(Input(), Admin, Ct));

        Ok(await service.UpdateAsync(created.Id, _ => Input(title: "Ny"), created.UpdatedAt, Admin, BuildWriteRule.NotHeld,
            "Godkjent forslag fra Claude", Ct));

        Assert.Equal("Godkjent forslag fra Claude", (await VersionsOf(db, created.Id))[1].Summary);
    }

    [Fact]
    public async Task Update_with_a_stale_updated_at_is_a_conflict_and_records_nothing()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateBuildService(db);
        var created = Ok(await service.CreateAsync(Input(), Admin, Ct));

        var result = await service.UpdateAsync(created.Id, _ => Input(title: "Ny"), created.UpdatedAt.AddSeconds(-1),
            Admin, BuildWriteRule.Any, null, Ct);

        Assert.Equal("The build was changed by someone else. Reload the page and try again.", result.Conflict);
        Assert.Single(await VersionsOf(db, created.Id));
        Assert.Equal("Gaming-PC", (await ReloadAsync(db, created.Id)).Translations.Single().Title);
    }

    [Fact]
    public async Task A_save_refused_as_changed_leaves_nothing_for_a_later_save_on_the_same_context()
    {
        await using var db = await postgres.NewContextAsync();
        var created = Ok(await CreateBuildService(db).CreateAsync(Input(title: "Original"), Admin, Ct));
        // This context reads the build, then another request changes it.
        await using var request = postgres.NewContextOn(db);
        await request.PcBuilds.SingleAsync(b => b.Id == created.Id, Ct);
        await using (var other = postgres.NewContextOn(db))
            await other.PcBuilds.Where(b => b.Id == created.Id).ExecuteUpdateAsync(s => s.SetProperty(b => b.PriceNok, 1), Ct);

        var result = await CreateBuildService(request).UpdateAsync(created.Id, _ => Input(title: "Stale"), null, Admin, BuildWriteRule.Any, null, Ct);

        Assert.Equal("The build was changed by someone else. Reload the page and try again.", result.Conflict);
        Assert.Equal(0, await request.SaveChangesAsync(Ct));
        var build = await ReloadAsync(db, created.Id);
        Assert.Equal(("Original", 1), (build.Translations.Single().Title, build.PriceNok));
        Assert.Single(await VersionsOf(db, created.Id));
    }

    [Fact]
    public async Task A_dropped_image_is_deleted_once_the_last_version_using_it_is_pruned()
    {
        await using var db = await postgres.NewContextAsync();
        var kept = await NewImageAsync(db);
        var dropped = await NewImageAsync(db);
        var service = CreateBuildService(db);
        var created = Ok(await service.CreateAsync(Input(imageIds: [kept, dropped]), Admin, Ct));

        // Versions 1 and 2 hold the dropped image. After 52 saves the newest 50 are versions 3 to 52.
        for (var i = 1; i <= 50; i++)
            Ok(await service.UpdateAsync(created.Id, _ => Input(title: $"Tittel {i}", imageIds: kept), null, Admin, BuildWriteRule.Any, null, Ct));
        Assert.True(await db.ContentImages.AnyAsync(i => i.Id == dropped, Ct));

        Ok(await service.UpdateAsync(created.Id, _ => Input(title: "Siste", imageIds: kept), null, Admin, BuildWriteRule.Any, null, Ct));

        await using var read = postgres.NewContextOn(db);
        Assert.False(await read.ContentImages.AnyAsync(i => i.Id == dropped, Ct));
        Assert.True(await read.ContentImages.AnyAsync(i => i.Id == kept, Ct));
    }

    [Fact]
    public async Task The_validator_runs_in_the_service()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateBuildService(db);

        var invalidCreate = await service.CreateAsync(Input(published: true), Admin, Ct);
        Assert.Contains("Components[0].ComponentConditionId", invalidCreate.ValidationErrors!.Keys);
        Assert.Empty(await db.PcBuilds.ToListAsync(Ct));

        var created = Ok(await service.CreateAsync(Input(), Admin, Ct));
        var invalidUpdate = await service.UpdateAsync(created.Id, _ => Input(published: true), null, Admin, BuildWriteRule.Any, null, Ct);
        Assert.Contains("Components[0].ComponentConditionId", invalidUpdate.ValidationErrors!.Keys);
        Assert.Single(await VersionsOf(db, created.Id));
    }

    [Fact]
    public async Task Restore_puts_back_the_content_and_keeps_the_sales_state()
    {
        await using var db = await postgres.NewContextAsync();
        var condition = await NewConditionAsync(db);
        var first = await NewImageAsync(db);
        var second = await NewImageAsync(db);
        var service = CreateBuildService(db);
        var created = Ok(await service.CreateAsync(Input(title: "Første", conditionId: condition, imageIds: first), Admin, Ct));
        var sold = new DateOnly(2026, 3, 14);
        var updated = Ok(await service.UpdateAsync(created.Id, _ =>
        {
            var input = Input(title: "Andre", price: 9990, published: true, availability: "Sold", imageIds: second);
            input.Components = [new BuildComponentInput { Name = "Ryzen 9", ComponentConditionId = condition }];
            input.SoldOn = sold;
            return input;
        }, null, Admin, BuildWriteRule.Any, null, Ct));

        var restored = Ok(await service.RestoreAsync(created.Id, 1, Admin, Ct));

        Assert.Equal("Første", restored.Translations.Single().Title);
        Assert.Equal("Ryzen 7", restored.Components.Single().Name);
        Assert.Equal([first], restored.ImageIds);
        Assert.Equal(18990, restored.PriceNok);
        Assert.True(restored.Published);
        Assert.Equal("Sold", restored.Availability);
        Assert.Equal(sold, restored.SoldOn);
        var last = (await VersionsOf(db, created.Id))[^1];
        Assert.Equal((3, ContentActions.Restore), (last.Number, last.Action));
        Assert.Equal("Andre", SnapshotOf(last).Translations.Single().Title);
        Assert.True(restored.UpdatedAt > updated.UpdatedAt);
    }

    [Fact]
    public async Task Restore_is_refused_while_an_order_holds_the_build()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateBuildService(db);
        var created = Ok(await service.CreateAsync(Input(title: "Første"), Admin, Ct));
        Ok(await service.UpdateAsync(created.Id, _ => Input(title: "Andre"), null, Admin, BuildWriteRule.Any, null, Ct));
        var order = NewOrder(created.Id);
        db.Orders.Add(order);
        await db.SaveChangesAsync(Ct);
        await db.PcBuilds.Where(b => b.Id == created.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.HeldByOrderId, order.Id).SetProperty(b => b.Availability, BuildAvailability.Reserved), Ct);

        var result = await CreateBuildService(postgres.NewContextOn(db)).RestoreAsync(created.Id, 1, Admin, Ct);

        Assert.Equal(BuildService.HeldMessage, result.Error);
        Assert.Equal(2, (await VersionsOf(db, created.Id)).Count);
        var build = await ReloadAsync(db, created.Id);
        Assert.Equal(("Andre", order.Id), (build.Translations.Single().Title, build.HeldByOrderId));
    }

    [Fact]
    public async Task Restore_with_a_stale_updated_at_is_a_conflict_and_changes_nothing()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateBuildService(db);
        var created = Ok(await service.CreateAsync(Input(title: "Første"), Admin, Ct));
        var updated = Ok(await service.UpdateAsync(created.Id, _ => Input(title: "Andre"), null, Admin, BuildWriteRule.Any, null, Ct));

        var stale = await CreateBuildService(postgres.NewContextOn(db)).RestoreAsync(created.Id, 1, Admin, Ct, created.UpdatedAt);

        Assert.NotNull(stale.Conflict);
        Assert.Equal("Andre", (await ReloadAsync(db, created.Id)).Translations.Single().Title);
        Assert.Equal(2, (await VersionsOf(db, created.Id)).Count);

        var restored = Ok(await CreateBuildService(postgres.NewContextOn(db)).RestoreAsync(created.Id, 1, Admin, Ct, updated.UpdatedAt));
        Assert.Equal("Første", restored.Translations.Single().Title);
    }

    [Fact]
    public async Task Restore_from_a_form_opened_before_a_hold_reports_the_hold()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateBuildService(db);
        var created = Ok(await service.CreateAsync(Input(title: "Første"), Admin, Ct));
        var updated = Ok(await service.UpdateAsync(created.Id, _ => Input(title: "Andre"), null, Admin, BuildWriteRule.Any, null, Ct));
        var order = NewOrder(created.Id);
        db.Orders.Add(order);
        await db.SaveChangesAsync(Ct);
        await db.PcBuilds.Where(b => b.Id == created.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.HeldByOrderId, order.Id).SetProperty(b => b.UpdatedAt, DateTime.UtcNow.AddSeconds(5)), Ct);

        var result = await CreateBuildService(postgres.NewContextOn(db)).RestoreAsync(created.Id, 1, Admin, Ct, updated.UpdatedAt);

        Assert.Equal(BuildService.HeldMessage, result.Error);
        Assert.Null(result.Conflict);
        Assert.Equal("Andre", (await ReloadAsync(db, created.Id)).Translations.Single().Title);
    }

    [Fact]
    public async Task Restore_and_delete_from_mcp_are_refused()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateBuildService(db);
        var created = Ok(await service.CreateAsync(Input(), Admin, Ct));
        Ok(await service.UpdateAsync(created.Id, _ => Input(title: "Ny"), null, Admin, BuildWriteRule.Any, null, Ct));

        Assert.Contains("admin", (await service.RestoreAsync(created.Id, 1, Claude, Ct)).Error);
        Assert.Contains("admin", (await service.DeleteAsync(created.Id, Claude, Ct)).Error);

        Assert.Equal("Ny", (await ReloadAsync(db, created.Id)).Translations.Single().Title);
        Assert.Equal(2, (await VersionsOf(db, created.Id)).Count);
    }

    [Fact]
    public async Task A_dropped_image_stays_while_a_version_uses_it_and_goes_with_the_build()
    {
        await using var db = await postgres.NewContextAsync();
        var kept = await NewImageAsync(db);
        var dropped = await NewImageAsync(db);
        var service = CreateBuildService(db);
        var created = Ok(await service.CreateAsync(Input(imageIds: [kept, dropped]), Admin, Ct));

        Ok(await service.UpdateAsync(created.Id, _ => Input(imageIds: kept), null, Admin, BuildWriteRule.Any, null, Ct));

        Assert.True(await db.ContentImages.AnyAsync(i => i.Id == dropped, Ct));
        Assert.Equal([kept], (await ReloadAsync(db, created.Id)).Images.Select(i => i.ContentImageId));

        Ok(await CreateBuildService(postgres.NewContextOn(db)).DeleteAsync(created.Id, Admin, Ct));

        await using var read = postgres.NewContextOn(db);
        Assert.False(await read.ContentImages.AnyAsync(i => i.Id == dropped || i.Id == kept, Ct));
        Assert.Empty(await VersionsOf(db, created.Id));
    }

    [Fact]
    public async Task Fifty_one_saves_keep_the_newest_fifty_versions()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateBuildService(db);
        var created = Ok(await service.CreateAsync(Input(), Admin, Ct));

        for (var i = 1; i <= 50; i++)
            Ok(await service.UpdateAsync(created.Id, _ => Input(title: $"Tittel {i}"), null, Admin, BuildWriteRule.Any, null, Ct));

        var versions = await VersionsOf(db, created.Id);
        Assert.Equal(ContentVersionService.KeepPerItem, versions.Count);
        Assert.Equal(Enumerable.Range(2, 50), versions.Select(v => v.Number));
    }

    [Fact]
    public async Task Mcp_create_lands_unpublished_and_names_the_client()
    {
        await using var db = await postgres.NewContextAsync();

        var input = Input(published: true, conditionId: await NewConditionAsync(db));

        var created = Ok(await CreateBuildService(db).CreateAsync(input, Claude, Ct));

        Assert.False(created.Published);
        Assert.True(input.Published);
        var version = Assert.Single(await VersionsOf(db, created.Id));
        Assert.Equal((ContentSources.Mcp, "Claude"), (version.Source, version.ClientName));
    }

    [Fact]
    public async Task Draft_only_refuses_a_build_that_is_not_a_draft_and_writes_nothing()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateBuildService(db);
        var created = Ok(await service.CreateAsync(Input(title: "Publisert", conditionId: await NewConditionAsync(db), published: true), Admin, Ct));

        var result = await service.UpdateAsync(created.Id, _ => Input(title: "Fra Claude"), created.UpdatedAt, Claude, BuildWriteRule.DraftOnly, null, Ct);

        Assert.True(result.PublishedRefused);
        Assert.Equal("Publisert", (await ReloadAsync(db, created.Id)).Translations.Single().Title);
        Assert.Single(await VersionsOf(db, created.Id));
    }

    [Fact]
    public async Task Not_held_refuses_a_held_build_and_writes_nothing()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateBuildService(db);
        var created = Ok(await service.CreateAsync(Input(), Admin, Ct));
        var order = NewOrder(created.Id);
        db.Orders.Add(order);
        await db.SaveChangesAsync(Ct);
        await db.PcBuilds.Where(b => b.Id == created.Id).ExecuteUpdateAsync(s => s.SetProperty(b => b.HeldByOrderId, order.Id), Ct);
        var held = await ReloadAsync(db, created.Id);

        var result = await CreateBuildService(postgres.NewContextOn(db)).UpdateAsync(created.Id, _ => Input(title: "Ny"),
            held.UpdatedAt, Admin, BuildWriteRule.NotHeld, null, Ct);

        Assert.Equal(BuildService.HeldMessage, result.Error);
        Assert.Single(await VersionsOf(db, created.Id));
    }

    [Fact]
    public async Task An_mcp_update_without_the_updated_at_is_refused()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateBuildService(db);
        var created = Ok(await service.CreateAsync(Input(), Claude, Ct));

        var result = await service.UpdateAsync(created.Id, _ => Input(title: "Ny"), null, Claude, BuildWriteRule.DraftOnly, null, Ct);

        Assert.NotNull(result.Error);
        Assert.Single(await VersionsOf(db, created.Id));
    }

    [Theory]
    [InlineData("fresh", true)]
    [InlineData("published", false)]
    [InlineData("held", false)]
    [InlineData("soldOn", false)]
    [InlineData("sold", false)]
    [InlineData("ordered", false)]
    public async Task Is_mcp_draft_follows_the_draft_rule(string state, bool draft)
    {
        await using var db = await postgres.NewContextAsync();
        var build = new PcBuild { Slug = "pc", Availability = BuildAvailability.Available };
        db.PcBuilds.Add(build);
        await db.SaveChangesAsync(Ct);
        var order = NewOrder(build.Id);
        db.Orders.Add(order);
        await db.SaveChangesAsync(Ct);
        if (state != "ordered") order.PcBuildId = null;

        switch (state)
        {
            case "published": build.Published = true; break;
            case "held": build.HeldByOrderId = order.Id; break;
            case "soldOn": build.SoldOn = new DateOnly(2026, 1, 2); break;
            case "sold": build.Availability = BuildAvailability.Sold; break;
        }
        await db.SaveChangesAsync(Ct);

        Assert.Equal(draft, await BuildService.IsMcpDraftAsync(db, build, Ct));
    }
}
