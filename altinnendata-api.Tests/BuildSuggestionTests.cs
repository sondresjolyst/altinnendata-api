using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Shop;
using altinnendata_api.Models;
using altinnendata_api.Models.Shop;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The admin side of suggestions: list, count, compare, approve, reject and the daily prune.</summary>
[Collection("postgres")]
public class BuildSuggestionTests(PostgresDatabase postgres) : TestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ChangeSource Admin = ChangeSource.Admin("admin-1");

    private static readonly ClaimsPrincipal Approver =
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "approver-1")], "Test"));

    private static CreateBuildDto Input(string title = "Gaming-PC", int? price = 18990, bool published = true,
        int? conditionId = null, int? classId = null, params string[] imageIds) => new()
    {
        Category = "gaming",
        Availability = "Available",
        PriceNok = price,
        Published = published,
        BuildClassId = classId,
        Translations = [new BuildTranslationInput { Locale = "no", Title = title, Summary = "Rask", Description = "Norsk" }],
        Components = [new BuildComponentInput { Name = "Ryzen 7", ComponentConditionId = conditionId, SortOrder = 0 }],
        ImageIds = [.. imageIds]
    };

    private BuildSuggestionService Service(ApplicationDbContext db) =>
        new(db, CreateBuildService(db), TimeProvider.System);

    private static async Task<int> NewConditionAsync(ApplicationDbContext db, string name = "Brukt")
    {
        var condition = new ComponentCondition
        {
            Key = $"brukt-{Guid.NewGuid():N}",
            Translations = [new ComponentConditionTranslation { Locale = "no", Name = name }]
        };
        db.ComponentConditions.Add(condition);
        await db.SaveChangesAsync(Ct);
        return condition.Id;
    }

    private static async Task<string> NewImageAsync(ApplicationDbContext db)
    {
        var image = new ContentImage { FileName = "a.png", ContentType = "image/png", StoredPath = $"{Guid.NewGuid():N}.png" };
        db.ContentImages.Add(image);
        await db.SaveChangesAsync(Ct);
        return image.Id;
    }

    /// <summary>A published build for sale, with every part given a condition.</summary>
    private async Task<BuildAdminDto> NewBuildAsync(ApplicationDbContext db, params string[] imageIds)
    {
        var condition = await NewConditionAsync(db);
        var result = await CreateBuildService(db).CreateAsync(Input(conditionId: condition, imageIds: imageIds), Admin, Ct);
        Assert.True(result.Succeeded);
        return result.Value!;
    }

    private static async Task<int> SuggestAsync(ApplicationDbContext db, BuildAdminDto build, CreateBuildDto proposed,
        string status = BuildSuggestionStatus.Pending, DateTime? decidedAt = null, DateTime? baseUpdatedAt = null)
    {
        var snapshot = BuildSnapshot.FromInput(proposed);
        var suggestion = new BuildSuggestion
        {
            PcBuildId = build.Id,
            BaseUpdatedAt = baseUpdatedAt ?? build.UpdatedAt,
            Snapshot = JsonSerializer.Serialize(snapshot, ContentVersionService.SnapshotOptions),
            Reason = "Prisen er for høy",
            ClientName = "Claude",
            CreatedByUserId = "admin-1",
            Status = status,
            DecidedAt = decidedAt,
            Images = snapshot.ImageIds.Distinct().Select(id => new BuildSuggestionImage { ContentImageId = id }).ToList()
        };
        db.BuildSuggestions.Add(suggestion);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        return suggestion.Id;
    }

    /// <summary>The build's own input with the price changed: a change that passes every rule.</summary>
    private static CreateBuildDto Cheaper(BuildAdminDto build, int price = 15000) => new()
    {
        Category = build.Category,
        Availability = build.Availability,
        PriceNok = price,
        Published = build.Published,
        Translations = build.Translations
            .Select(t => new BuildTranslationInput { Locale = t.Locale, Title = t.Title, Summary = t.Summary, Description = t.Description })
            .ToList(),
        Components = build.Components
            .Select(c => new BuildComponentInput { Name = c.Name, ComponentConditionId = c.Condition?.Id, SortOrder = c.SortOrder })
            .ToList(),
        ImageIds = build.ImageIds.ToList()
    };

    private async Task<BuildSuggestion> ReadSuggestionAsync(ApplicationDbContext db, int id)
    {
        await using var read = postgres.NewContextOn(db);
        return await read.BuildSuggestions.AsNoTracking().SingleAsync(s => s.Id == id, Ct);
    }

    private async Task<PcBuild> ReadBuildAsync(ApplicationDbContext db, int id)
    {
        await using var read = postgres.NewContextOn(db);
        return await read.PcBuilds.AsNoTracking().SingleAsync(b => b.Id == id, Ct);
    }

    private async Task<List<ContentVersion>> VersionsOf(ApplicationDbContext db, int id)
    {
        await using var read = postgres.NewContextOn(db);
        return await read.ContentVersions.AsNoTracking()
            .Where(v => v.EntityType == ContentEntityTypes.Build && v.EntityId == id)
            .OrderBy(v => v.Number).ToListAsync(Ct);
    }

    /// <summary>The problem code of <paramref name="result"/>, or null when it is not a problem with a code.</summary>
    private static string? Code(IResult result) =>
        result is ProblemHttpResult problem && problem.ProblemDetails.Extensions.TryGetValue("code", out var code)
            ? code as string
            : null;

    private static int StatusOf(IResult result) =>
        Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode ?? 200;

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
    public async Task Approve_applies_the_snapshot_records_an_admin_version_and_marks_approved()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var id = await SuggestAsync(db, build, Cheaper(build));

        var result = await BuildSuggestionEndpoints.Approve(id, Service(db), Approver, Ct);

        Assert.Equal(StatusCodes.Status200OK, StatusOf(result));
        Assert.Equal(15000, (await ReadBuildAsync(db, build.Id)).PriceNok);
        var version = (await VersionsOf(db, build.Id)).Last();
        Assert.Equal((ContentSources.Admin, "approver-1", "Godkjent forslag fra Claude"), (version.Source, version.UserId, version.Summary));
        var suggestion = await ReadSuggestionAsync(db, id);
        Assert.Equal(BuildSuggestionStatus.Approved, suggestion.Status);
        Assert.Equal("approver-1", suggestion.DecidedByUserId);
        Assert.NotNull(suggestion.DecidedAt);
    }

    [Fact]
    public async Task Approve_after_an_admin_edit_marks_outdated_and_changes_nothing()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var id = await SuggestAsync(db, build, Cheaper(build));
        var edited = await CreateBuildService(db).UpdateAsync(build.Id, _ => Cheaper(build, 17000), build.UpdatedAt,
            Admin, BuildWriteRule.Any, null, Ct);
        Assert.True(edited.Succeeded);
        var versionsBefore = (await VersionsOf(db, build.Id)).Count;

        var result = await BuildSuggestionEndpoints.Approve(id, Service(db), Approver, Ct);

        Assert.Equal(StatusCodes.Status409Conflict, StatusOf(result));
        Assert.Equal("suggestionOutdated", Code(result));
        Assert.Equal(17000, (await ReadBuildAsync(db, build.Id)).PriceNok);
        Assert.Equal(versionsBefore, (await VersionsOf(db, build.Id)).Count);
        var suggestion = await ReadSuggestionAsync(db, id);
        Assert.Equal(BuildSuggestionStatus.Outdated, suggestion.Status);
        Assert.Equal(BuildSuggestionOutdatedReason.Changed, suggestion.OutdatedReason);
        Assert.NotNull(suggestion.DecidedAt);
    }

    [Fact]
    public async Task Approve_after_a_checkout_hold_marks_outdated_and_the_hold_stays()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var id = await SuggestAsync(db, build, Cheaper(build));
        var order = NewOrder(build.Id);
        db.Orders.Add(order);
        await db.SaveChangesAsync(Ct);
        Assert.True(await BuildHold.TryHoldAsync(db, build.Id, order.Id, 1, Ct));

        var result = await BuildSuggestionEndpoints.Approve(id, Service(db), Approver, Ct);

        Assert.Equal("suggestionOutdated", Code(result));
        var after = await ReadBuildAsync(db, build.Id);
        Assert.Equal(order.Id, after.HeldByOrderId);
        Assert.Equal(18990, after.PriceNok);
        var suggestion = await ReadSuggestionAsync(db, id);
        Assert.Equal(BuildSuggestionStatus.Outdated, suggestion.Status);
        Assert.Equal(BuildSuggestionOutdatedReason.Held, suggestion.OutdatedReason);
    }

    [Fact]
    public async Task Approve_records_the_held_reason_for_a_hold_placed_after_its_own_check()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var id = await SuggestAsync(db, build, Cheaper(build));
        var order = NewOrder(build.Id);
        db.Orders.Add(order);
        await db.SaveChangesAsync(Ct);
        // The checkout holds the build right after approve has checked for a hold, before the save locks the row.
        await using var approving = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(db.Database.GetConnectionString())
            .AddInterceptors(new AfterQueryContaining("\"HeldByOrderId\" IS NOT NULL", async () =>
            {
                await using var checkout = postgres.NewContextOn(db);
                Assert.True(await BuildHold.TryHoldAsync(checkout, build.Id, order.Id, 1, Ct));
            }))
            .Options);

        var result = await BuildSuggestionEndpoints.Approve(id, Service(approving), Approver, Ct);

        Assert.Equal("suggestionOutdated", Code(result));
        Assert.Equal(order.Id, (await ReadBuildAsync(db, build.Id)).HeldByOrderId);
        Assert.Equal(BuildSuggestionOutdatedReason.Held, (await ReadSuggestionAsync(db, id)).OutdatedReason);
    }

    /// <summary>Runs <paramref name="change"/> once, right after the first query whose text contains <paramref name="text"/>.</summary>
    private sealed class AfterQueryContaining(string text, Func<Task> change) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        private int _ran;

        public override async ValueTask<System.Data.Common.DbDataReader> ReaderExecutedAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData eventData,
            System.Data.Common.DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(text, StringComparison.Ordinal) && Interlocked.Exchange(ref _ran, 1) == 0) await change();
            return result;
        }
    }

    [Fact]
    public async Task Approve_of_a_snapshot_that_fails_the_for_sale_rule_returns_400_and_stays_pending()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var proposed = Cheaper(build);
        proposed.Components = [new BuildComponentInput { Name = "Ryzen 9", SortOrder = 0 }];
        var id = await SuggestAsync(db, build, proposed);

        var result = await BuildSuggestionEndpoints.Approve(id, Service(db), Approver, Ct);

        Assert.Equal(StatusCodes.Status400BadRequest, StatusOf(result));
        Assert.Equal(BuildSuggestionStatus.Pending, (await ReadSuggestionAsync(db, id)).Status);
        Assert.Equal(18990, (await ReadBuildAsync(db, build.Id)).PriceNok);
    }

    [Fact]
    public async Task Reject_marks_rejected_and_changes_nothing()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var id = await SuggestAsync(db, build, Cheaper(build));
        var versionsBefore = (await VersionsOf(db, build.Id)).Count;

        var result = await BuildSuggestionEndpoints.Reject(id, Service(db), Approver, Ct);

        Assert.Equal(StatusCodes.Status200OK, StatusOf(result));
        var suggestion = await ReadSuggestionAsync(db, id);
        Assert.Equal(BuildSuggestionStatus.Rejected, suggestion.Status);
        Assert.Equal("approver-1", suggestion.DecidedByUserId);
        Assert.NotNull(suggestion.DecidedAt);
        Assert.Equal(18990, (await ReadBuildAsync(db, build.Id)).PriceNok);
        Assert.Equal(versionsBefore, (await VersionsOf(db, build.Id)).Count);
    }

    [Fact]
    public async Task A_decided_suggestion_cannot_be_approved_or_rejected_again()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var id = await SuggestAsync(db, build, Cheaper(build));
        Assert.Equal(StatusCodes.Status200OK, StatusOf(await BuildSuggestionEndpoints.Approve(id, Service(db), Approver, Ct)));

        var again = await BuildSuggestionEndpoints.Approve(id, Service(db), Approver, Ct);
        var reject = await BuildSuggestionEndpoints.Reject(id, Service(db), Approver, Ct);

        Assert.Equal((StatusCodes.Status409Conflict, "suggestionDecided"), (StatusOf(again), Code(again)));
        Assert.Equal((StatusCodes.Status409Conflict, "suggestionDecided"), (StatusOf(reject), Code(reject)));
        Assert.Equal(BuildSuggestionStatus.Approved, (await ReadSuggestionAsync(db, id)).Status);
    }

    [Fact]
    public async Task Two_approvals_at_once_apply_the_suggestion_once()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var id = await SuggestAsync(db, build, Cheaper(build));
        var versionsBefore = (await VersionsOf(db, build.Id)).Count;
        await using var first = postgres.NewContextOn(db);
        await using var second = postgres.NewContextOn(db);

        var results = await Task.WhenAll(
            BuildSuggestionEndpoints.Approve(id, Service(first), Approver, Ct),
            BuildSuggestionEndpoints.Approve(id, Service(second), Approver, Ct));

        Assert.Single(results, r => StatusOf(r) == StatusCodes.Status200OK);
        Assert.Single(results, r => StatusOf(r) == StatusCodes.Status409Conflict && Code(r) == "suggestionDecided");
        Assert.Equal(versionsBefore + 1, (await VersionsOf(db, build.Id)).Count);
        Assert.Equal(BuildSuggestionStatus.Approved, (await ReadSuggestionAsync(db, id)).Status);
    }

    [Fact]
    public async Task Approve_and_reject_at_once_leave_the_build_matching_the_decision()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var id = await SuggestAsync(db, build, Cheaper(build));
        await using var first = postgres.NewContextOn(db);
        await using var second = postgres.NewContextOn(db);

        var results = await Task.WhenAll(
            BuildSuggestionEndpoints.Approve(id, Service(first), Approver, Ct),
            BuildSuggestionEndpoints.Reject(id, Service(second), Approver, Ct));

        Assert.Single(results, r => StatusOf(r) == StatusCodes.Status200OK);
        Assert.Single(results, r => Code(r) == "suggestionDecided");
        var status = (await ReadSuggestionAsync(db, id)).Status;
        Assert.Equal(status == BuildSuggestionStatus.Approved ? 15000 : 18990, (await ReadBuildAsync(db, build.Id)).PriceNok);
    }

    [Fact]
    public async Task Approving_one_suggestion_shows_the_others_as_outdated_by_a_change()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var firstId = await SuggestAsync(db, build, Cheaper(build, 15000));
        var secondId = await SuggestAsync(db, build, Cheaper(build, 14000));

        Assert.Equal(StatusCodes.Status200OK, StatusOf(await BuildSuggestionEndpoints.Approve(firstId, Service(db), Approver, Ct)));
        var list = Assert.IsType<Ok<List<BuildSuggestionDto>>>(await BuildSuggestionEndpoints.List(Service(db), Ct)).Value!;

        var second = Assert.Single(list, s => s.Id == secondId);
        Assert.Equal((BuildSuggestionStatus.Outdated, BuildSuggestionOutdatedReason.Changed), (second.Status, second.OutdatedReason));
        Assert.NotNull(second.DecidedAt);
        Assert.Null((await ReadSuggestionAsync(db, secondId)).DecidedByUserId);
        Assert.Equal(BuildSuggestionStatus.Approved, Assert.Single(list, s => s.Id == firstId).Status);
        Assert.Equal("suggestionDecided", Code(await BuildSuggestionEndpoints.Approve(secondId, Service(db), Approver, Ct)));
        Assert.Equal(15000, (await ReadBuildAsync(db, build.Id)).PriceNok);
    }

    [Fact]
    public async Task A_pending_suggestion_for_a_held_build_shows_as_outdated_by_the_hold()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var id = await SuggestAsync(db, build, Cheaper(build));
        var order = NewOrder(build.Id);
        db.Orders.Add(order);
        await db.SaveChangesAsync(Ct);
        Assert.True(await BuildHold.TryHoldAsync(db, build.Id, order.Id, 1, Ct));

        var detail = Assert.IsType<Ok<BuildSuggestionDetailDto>>(await BuildSuggestionEndpoints.Get(id, Service(db), Ct)).Value!;
        var pending = Assert.IsType<Ok<List<BuildSuggestionDto>>>(
            await BuildSuggestionEndpoints.List(Service(db), Ct, BuildSuggestionStatus.Pending)).Value!;

        Assert.Equal((BuildSuggestionStatus.Outdated, BuildSuggestionOutdatedReason.Held),
            (detail.Suggestion.Status, detail.Suggestion.OutdatedReason));
        Assert.DoesNotContain(pending, s => s.Id == id);
        Assert.Equal(order.Id, (await ReadBuildAsync(db, build.Id)).HeldByOrderId);
    }

    [Fact]
    public async Task Count_leaves_out_suggestions_the_build_has_changed_since()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var fresh = await SuggestAsync(db, build, Cheaper(build));
        var stale = await SuggestAsync(db, build, Cheaper(build), baseUpdatedAt: build.UpdatedAt.AddSeconds(-5));

        var result = Assert.IsType<Ok<BuildSuggestionCountDto>>(await BuildSuggestionEndpoints.Count(Service(db), Ct));

        Assert.Equal(1, result.Value!.Pending);
        Assert.Equal(BuildSuggestionStatus.Pending, (await ReadSuggestionAsync(db, fresh)).Status);
        Assert.Equal(BuildSuggestionOutdatedReason.Changed, (await ReadSuggestionAsync(db, stale)).OutdatedReason);
    }

    [Fact]
    public async Task Approve_or_reject_of_an_unknown_suggestion_is_404()
    {
        await using var db = await postgres.NewContextAsync();

        Assert.IsType<NotFound>(await BuildSuggestionEndpoints.Approve(999, Service(db), Approver, Ct));
        Assert.IsType<NotFound>(await BuildSuggestionEndpoints.Reject(999, Service(db), Approver, Ct));
        Assert.IsType<NotFound>(await BuildSuggestionEndpoints.Get(999, Service(db), Ct));
    }

    [Fact]
    public async Task Count_counts_pending_suggestions_only()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        await SuggestAsync(db, build, Cheaper(build));
        await SuggestAsync(db, build, Cheaper(build));
        await SuggestAsync(db, build, Cheaper(build), BuildSuggestionStatus.Rejected, DateTime.UtcNow);
        await SuggestAsync(db, build, Cheaper(build), BuildSuggestionStatus.Outdated, DateTime.UtcNow);

        var result = Assert.IsType<Ok<BuildSuggestionCountDto>>(await BuildSuggestionEndpoints.Count(Service(db), Ct));

        Assert.Equal(2, result.Value!.Pending);
    }

    [Fact]
    public async Task List_filters_by_status_and_names_the_build()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var pending = await SuggestAsync(db, build, Cheaper(build));
        await SuggestAsync(db, build, Cheaper(build), BuildSuggestionStatus.Rejected, DateTime.UtcNow);

        var all = Assert.IsType<Ok<List<BuildSuggestionDto>>>(await BuildSuggestionEndpoints.List(Service(db), Ct)).Value!;
        var onlyPending = Assert.IsType<Ok<List<BuildSuggestionDto>>>(
            await BuildSuggestionEndpoints.List(Service(db), Ct, BuildSuggestionStatus.Pending)).Value!;

        Assert.Equal(2, all.Count);
        var item = Assert.Single(onlyPending);
        Assert.Equal((pending, build.Id, "Gaming-PC", build.Slug, "Claude", "Prisen er for høy", BuildSuggestionStatus.Pending),
            (item.Id, item.BuildId, item.BuildTitle, item.BuildSlug, item.ClientName, item.Reason, item.Status));
        Assert.Equal(StatusCodes.Status400BadRequest, StatusOf(await BuildSuggestionEndpoints.List(Service(db), Ct, "unknown")));
    }

    [Fact]
    public async Task Get_returns_the_proposed_build_in_the_admin_shape_next_to_the_current_one()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var newCondition = await NewConditionAsync(db, "Ny");
        var buildClass = new BuildClass { Key = $"gaming-{Guid.NewGuid():N}", Translations = [new BuildClassTranslation { Locale = "no", Name = "Gaming" }] };
        db.BuildClasses.Add(buildClass);
        await db.SaveChangesAsync(Ct);
        var proposed = Cheaper(build);
        proposed.BuildClassId = buildClass.Id;
        proposed.Components = [new BuildComponentInput { Name = "Ryzen 9", ComponentConditionId = newCondition, SortOrder = 0 }];
        var id = await SuggestAsync(db, build, proposed);

        var detail = Assert.IsType<Ok<BuildSuggestionDetailDto>>(await BuildSuggestionEndpoints.Get(id, Service(db), Ct)).Value!;

        Assert.Equal(id, detail.Suggestion.Id);
        Assert.Equal(18990, detail.Current.PriceNok);
        Assert.Equal(15000, detail.Proposed.PriceNok);
        Assert.Equal((build.Id, build.Slug, build.UpdatedAt), (detail.Proposed.Id, detail.Proposed.Slug, detail.Proposed.UpdatedAt));
        Assert.Equal("Gaming", detail.Proposed.BuildClass?.Name);
        var part = Assert.Single(detail.Proposed.Components);
        Assert.Equal(("Ryzen 9", "Ny"), (part.Name, part.Condition?.Name));
        Assert.Equal("Ny", Assert.Single(detail.Proposed.Conditions).Name);
        Assert.True(detail.Proposed.AllPartsHaveCondition);
        Assert.Equal("Gaming-PC", detail.Proposed.Translations.Single().Title);
    }

    [Fact]
    public async Task Prune_deletes_decided_suggestions_past_30_days_with_their_unused_images()
    {
        await using var db = await postgres.NewContextAsync();
        var shared = await NewImageAsync(db);
        var build = await NewBuildAsync(db, shared);
        var oldImage = await NewImageAsync(db);
        var youngImage = await NewImageAsync(db);
        var pendingImage = await NewImageAsync(db);
        var now = DateTime.UtcNow;

        var old = Cheaper(build);
        old.ImageIds = [shared, oldImage];
        var oldId = await SuggestAsync(db, build, old, BuildSuggestionStatus.Rejected, now.AddDays(-31));
        var young = Cheaper(build);
        young.ImageIds = [youngImage];
        var youngId = await SuggestAsync(db, build, young, BuildSuggestionStatus.Approved, now.AddDays(-29));
        var pending = Cheaper(build);
        pending.ImageIds = [pendingImage];
        var pendingId = await SuggestAsync(db, build, pending, baseUpdatedAt: build.UpdatedAt);
        await db.BuildSuggestions.Where(s => s.Id == pendingId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, now.AddDays(-400)), Ct);

        var deleted = await BuildSuggestionPrune.PruneAsync(db, CreateImageService(db), now, Ct);

        Assert.Equal(1, deleted);
        await using var read = postgres.NewContextOn(db);
        Assert.Equal([youngId, pendingId], await read.BuildSuggestions.OrderBy(s => s.Id).Select(s => s.Id).ToListAsync(Ct));
        Assert.False(await read.BuildSuggestions.AnyAsync(s => s.Id == oldId, Ct));
        Assert.False(await read.ContentImages.AnyAsync(i => i.Id == oldImage, Ct));
        Assert.True(await read.ContentImages.AnyAsync(i => i.Id == shared, Ct));
        Assert.True(await read.ContentImages.AnyAsync(i => i.Id == youngImage, Ct));
        Assert.True(await read.ContentImages.AnyAsync(i => i.Id == pendingImage, Ct));
    }
}
