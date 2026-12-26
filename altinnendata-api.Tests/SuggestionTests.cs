using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Features.Articles;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Faq;
using altinnendata_api.Features.Shop;
using altinnendata_api.Features.Suggestions;
using altinnendata_api.Models;
using altinnendata_api.Models.Shop;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The admin side of suggestions: list, count, compare, approve, reject and the daily prune.</summary>
[Collection("postgres")]
public class SuggestionTests(PostgresDatabase postgres) : TestBase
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

    private static SuggestionService Service(ApplicationDbContext db) => CreateSuggestionService(db);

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

    /// <summary>
    /// Stores a suggestion as suggest_build_change does, with the build as it is now as its base. A
    /// <paramref name="legacy"/> suggestion has no base snapshot, like one made before it was stored.
    /// </summary>
    private static async Task<int> SuggestAsync(ApplicationDbContext db, BuildAdminDto build, CreateBuildDto proposed,
        string status = ContentSuggestionStatus.Pending, DateTime? decidedAt = null, DateTime? baseUpdatedAt = null,
        bool legacy = false)
    {
        var snapshot = BuildSnapshot.FromInput(proposed);
        var current = await CurrentAsync(db, build.Id);
        var suggestion = new ContentSuggestion
        {
            EntityType = ContentEntityTypes.Build,
            EntityId = build.Id,
            BaseUpdatedAt = baseUpdatedAt ?? build.UpdatedAt,
            Snapshot = JsonSerializer.Serialize(snapshot, ContentVersionService.SnapshotOptions),
            BaseSnapshot = legacy ? null : JsonSerializer.Serialize(current, ContentVersionService.SnapshotOptions),
            Reason = "Prisen er for høy",
            ClientName = "Claude",
            CreatedByUserId = "admin-1",
            Status = status,
            DecidedAt = decidedAt,
            Images = snapshot.ImageIds.Distinct().Select(id => new ContentSuggestionImage { ContentImageId = id }).ToList()
        };
        db.ContentSuggestions.Add(suggestion);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        return suggestion.Id;
    }

    /// <summary>A suggestion of <paramref name="change"/> made to the build as it is now.</summary>
    private static async Task<int> SuggestAsync(ApplicationDbContext db, BuildAdminDto build, Func<BuildSnapshot, BuildSnapshot> change) =>
        await SuggestAsync(db, build, change(await CurrentAsync(db, build.Id)).ToInput());

    /// <summary>The build as it is now, as a snapshot.</summary>
    private static async Task<BuildSnapshot> CurrentAsync(ApplicationDbContext db, int id)
    {
        db.ChangeTracker.Clear();
        return BuildSnapshot.From((await BuildQueries.FindWithGraphAsync(db, b => b.Id == id, Ct))!);
    }

    /// <summary>An admin save of <paramref name="change"/> through the form's save.</summary>
    private static async Task EditAsync(ApplicationDbContext db, int id, Func<BuildSnapshot, BuildSnapshot> change)
    {
        var result = await CreateBuildService(db).UpdateAsync(id, loaded => change(BuildSnapshot.From(loaded)).ToInput(), null,
            Admin, BuildWriteRule.Any, null, Ct);
        Assert.True(result.Succeeded);
        db.ChangeTracker.Clear();
    }

    private static BuildSnapshot WithCondition(BuildSnapshot s, int conditionId) =>
        s with { Components = s.Components.Select(c => c with { ComponentConditionId = conditionId }).ToList() };

    private static BuildAdminDto Proposed(SuggestionDetailDto detail) => Assert.IsType<BuildAdminDto>(detail.Proposed);

    private static BuildAdminDto Current(SuggestionDetailDto detail) => Assert.IsType<BuildAdminDto>(detail.Current);

    private async Task<SuggestionDto> PendingOrOutdatedAsync(ApplicationDbContext db, int id)
    {
        var list = Assert.IsType<Ok<List<SuggestionDto>>>(await SuggestionEndpoints.List(Service(db), Ct)).Value!;
        return Assert.Single(list, s => s.Id == id);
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

    private async Task<ContentSuggestion> ReadSuggestionAsync(ApplicationDbContext db, int id)
    {
        await using var read = postgres.NewContextOn(db);
        return await read.ContentSuggestions.AsNoTracking().SingleAsync(s => s.Id == id, Ct);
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

        var result = await SuggestionEndpoints.Approve(id, Service(db), Approver, Ct);

        Assert.Equal(StatusCodes.Status200OK, StatusOf(result));
        Assert.Equal(15000, (await ReadBuildAsync(db, build.Id)).PriceNok);
        var version = (await VersionsOf(db, build.Id)).Last();
        Assert.Equal((ContentSources.Admin, "approver-1", "Godkjent forslag fra Claude"), (version.Source, version.UserId, version.Summary));
        var suggestion = await ReadSuggestionAsync(db, id);
        Assert.Equal(ContentSuggestionStatus.Approved, suggestion.Status);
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

        var result = await SuggestionEndpoints.Approve(id, Service(db), Approver, Ct);

        Assert.Equal(StatusCodes.Status409Conflict, StatusOf(result));
        Assert.Equal("suggestionOutdated", Code(result));
        Assert.Equal(17000, (await ReadBuildAsync(db, build.Id)).PriceNok);
        Assert.Equal(versionsBefore, (await VersionsOf(db, build.Id)).Count);
        var suggestion = await ReadSuggestionAsync(db, id);
        Assert.Equal(ContentSuggestionStatus.Outdated, suggestion.Status);
        Assert.Equal(ContentSuggestionOutdatedReason.Changed, suggestion.OutdatedReason);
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

        var result = await SuggestionEndpoints.Approve(id, Service(db), Approver, Ct);

        Assert.Equal("suggestionOutdated", Code(result));
        var after = await ReadBuildAsync(db, build.Id);
        Assert.Equal(order.Id, after.HeldByOrderId);
        Assert.Equal(18990, after.PriceNok);
        var suggestion = await ReadSuggestionAsync(db, id);
        Assert.Equal(ContentSuggestionStatus.Outdated, suggestion.Status);
        Assert.Equal(ContentSuggestionOutdatedReason.Held, suggestion.OutdatedReason);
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

        var result = await SuggestionEndpoints.Approve(id, Service(approving), Approver, Ct);

        Assert.Equal("suggestionOutdated", Code(result));
        Assert.Equal(order.Id, (await ReadBuildAsync(db, build.Id)).HeldByOrderId);
        Assert.Equal(ContentSuggestionOutdatedReason.Held, (await ReadSuggestionAsync(db, id)).OutdatedReason);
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

        var result = await SuggestionEndpoints.Approve(id, Service(db), Approver, Ct);

        Assert.Equal(StatusCodes.Status400BadRequest, StatusOf(result));
        Assert.Equal(ContentSuggestionStatus.Pending, (await ReadSuggestionAsync(db, id)).Status);
        Assert.Equal(18990, (await ReadBuildAsync(db, build.Id)).PriceNok);
    }

    [Fact]
    public async Task Reject_marks_rejected_and_changes_nothing()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var id = await SuggestAsync(db, build, Cheaper(build));
        var versionsBefore = (await VersionsOf(db, build.Id)).Count;

        var result = await SuggestionEndpoints.Reject(id, Service(db), Approver, Ct);

        Assert.Equal(StatusCodes.Status200OK, StatusOf(result));
        var suggestion = await ReadSuggestionAsync(db, id);
        Assert.Equal(ContentSuggestionStatus.Rejected, suggestion.Status);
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
        Assert.Equal(StatusCodes.Status200OK, StatusOf(await SuggestionEndpoints.Approve(id, Service(db), Approver, Ct)));

        var again = await SuggestionEndpoints.Approve(id, Service(db), Approver, Ct);
        var reject = await SuggestionEndpoints.Reject(id, Service(db), Approver, Ct);

        Assert.Equal((StatusCodes.Status409Conflict, "suggestionDecided"), (StatusOf(again), Code(again)));
        Assert.Equal((StatusCodes.Status409Conflict, "suggestionDecided"), (StatusOf(reject), Code(reject)));
        Assert.Equal(ContentSuggestionStatus.Approved, (await ReadSuggestionAsync(db, id)).Status);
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
            SuggestionEndpoints.Approve(id, Service(first), Approver, Ct),
            SuggestionEndpoints.Approve(id, Service(second), Approver, Ct));

        Assert.Single(results, r => StatusOf(r) == StatusCodes.Status200OK);
        Assert.Single(results, r => StatusOf(r) == StatusCodes.Status409Conflict && Code(r) == "suggestionDecided");
        Assert.Equal(versionsBefore + 1, (await VersionsOf(db, build.Id)).Count);
        Assert.Equal(ContentSuggestionStatus.Approved, (await ReadSuggestionAsync(db, id)).Status);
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
            SuggestionEndpoints.Approve(id, Service(first), Approver, Ct),
            SuggestionEndpoints.Reject(id, Service(second), Approver, Ct));

        Assert.Single(results, r => StatusOf(r) == StatusCodes.Status200OK);
        Assert.Single(results, r => Code(r) == "suggestionDecided");
        var status = (await ReadSuggestionAsync(db, id)).Status;
        Assert.Equal(status == ContentSuggestionStatus.Approved ? 15000 : 18990, (await ReadBuildAsync(db, build.Id)).PriceNok);
    }

    [Fact]
    public async Task Approving_one_suggestion_shows_the_others_as_outdated_by_a_change()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var firstId = await SuggestAsync(db, build, Cheaper(build, 15000));
        var secondId = await SuggestAsync(db, build, Cheaper(build, 14000));

        Assert.Equal(StatusCodes.Status200OK, StatusOf(await SuggestionEndpoints.Approve(firstId, Service(db), Approver, Ct)));
        var list = Assert.IsType<Ok<List<SuggestionDto>>>(await SuggestionEndpoints.List(Service(db), Ct)).Value!;

        var second = Assert.Single(list, s => s.Id == secondId);
        Assert.Equal((ContentSuggestionStatus.Outdated, ContentSuggestionOutdatedReason.Changed), (second.Status, second.OutdatedReason));
        Assert.NotNull(second.DecidedAt);
        Assert.Null((await ReadSuggestionAsync(db, secondId)).DecidedByUserId);
        Assert.Equal(ContentSuggestionStatus.Approved, Assert.Single(list, s => s.Id == firstId).Status);
        Assert.Equal("suggestionDecided", Code(await SuggestionEndpoints.Approve(secondId, Service(db), Approver, Ct)));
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

        var detail = Assert.IsType<Ok<SuggestionDetailDto>>(await SuggestionEndpoints.Get(id, Service(db), Ct)).Value!;
        var pending = Assert.IsType<Ok<List<SuggestionDto>>>(
            await SuggestionEndpoints.List(Service(db), Ct, ContentSuggestionStatus.Pending)).Value!;

        Assert.Equal((ContentSuggestionStatus.Outdated, ContentSuggestionOutdatedReason.Held),
            (detail.Suggestion.Status, detail.Suggestion.OutdatedReason));
        Assert.DoesNotContain(pending, s => s.Id == id);
        Assert.Equal(order.Id, (await ReadBuildAsync(db, build.Id)).HeldByOrderId);
    }

    [Fact]
    public async Task Approving_a_price_suggestion_keeps_a_condition_suggestion_pending_and_its_approval_keeps_the_new_price()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var newCondition = await NewConditionAsync(db, "Ny");
        var price = await SuggestAsync(db, build, s => s with { PriceNok = 15000 });
        var condition = await SuggestAsync(db, build, s => WithCondition(s, newCondition));

        Assert.Equal(StatusCodes.Status200OK, StatusOf(await SuggestionEndpoints.Approve(price, Service(db), Approver, Ct)));
        Assert.Equal(ContentSuggestionStatus.Pending, (await PendingOrOutdatedAsync(db, condition)).Status);

        var detail = Assert.IsType<Ok<SuggestionDetailDto>>(await SuggestionEndpoints.Get(condition, Service(db), Ct)).Value!;
        Assert.Equal((15000, 15000), (Current(detail).PriceNok, Proposed(detail).PriceNok));
        Assert.Equal("Ny", Assert.Single(Proposed(detail).Components).Condition?.Name);

        Assert.Equal(StatusCodes.Status200OK, StatusOf(await SuggestionEndpoints.Approve(condition, Service(db), Approver, Ct)));
        var after = await CurrentAsync(db, build.Id);
        Assert.Equal(15000, after.PriceNok);
        Assert.Equal(newCondition, Assert.Single(after.Components).ComponentConditionId);
        Assert.Equal(ContentSuggestionStatus.Approved, (await ReadSuggestionAsync(db, condition)).Status);
    }

    [Fact]
    public async Task An_admin_edit_of_another_field_keeps_a_suggestion_pending_and_approval_applies_on_top()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var id = await SuggestAsync(db, build, s => s with { PriceNok = 15000 });
        await EditAsync(db, build.Id, s => s with { FinnUrl = "https://www.finn.no/1", Translations = [s.Translations[0] with { Summary = "Raskere" }] });

        Assert.Equal(ContentSuggestionStatus.Pending, (await PendingOrOutdatedAsync(db, id)).Status);
        var detail = Assert.IsType<Ok<SuggestionDetailDto>>(await SuggestionEndpoints.Get(id, Service(db), Ct)).Value!;
        Assert.Equal(("https://www.finn.no/1", 15000), (Proposed(detail).FinnUrl, Proposed(detail).PriceNok));
        Assert.Equal("Raskere", Proposed(detail).Translations.Single().Summary);

        Assert.Equal(StatusCodes.Status200OK, StatusOf(await SuggestionEndpoints.Approve(id, Service(db), Approver, Ct)));
        var after = await CurrentAsync(db, build.Id);
        Assert.Equal((15000, "https://www.finn.no/1", "Raskere"), (after.PriceNok, after.FinnUrl, after.Translations.Single().Summary));
    }

    [Fact]
    public async Task An_admin_edit_of_the_same_field_makes_a_suggestion_outdated()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var id = await SuggestAsync(db, build, s => s with { PriceNok = 15000 });
        await EditAsync(db, build.Id, s => s with { PriceNok = 17000 });

        var listed = await PendingOrOutdatedAsync(db, id);

        Assert.Equal((ContentSuggestionStatus.Outdated, ContentSuggestionOutdatedReason.Changed), (listed.Status, listed.OutdatedReason));
        Assert.Equal(17000, (await ReadBuildAsync(db, build.Id)).PriceNok);
    }

    [Fact]
    public async Task A_change_to_the_english_text_keeps_a_suggestion_for_the_norwegian_text_pending()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        await EditAsync(db, build.Id, s => s with { Translations = [.. s.Translations, new BuildSnapshotTranslation("en", "Gaming PC", "Fast", "English")] });
        var id = await SuggestAsync(db, build, s => s with { Translations = [s.Translations[0] with { Summary = "Veldig rask" }, s.Translations[1]] });
        await EditAsync(db, build.Id, s => s with { Translations = [s.Translations[0], s.Translations[1] with { Summary = "Very fast" }] });

        Assert.Equal(ContentSuggestionStatus.Pending, (await PendingOrOutdatedAsync(db, id)).Status);
        Assert.Equal(StatusCodes.Status200OK, StatusOf(await SuggestionEndpoints.Approve(id, Service(db), Approver, Ct)));
        var after = await CurrentAsync(db, build.Id);
        Assert.Equal(["Veldig rask", "Very fast"], after.Translations.Select(t => t.Summary));
    }

    [Fact]
    public async Task Approving_a_suggestion_whose_change_is_already_in_place_marks_it_outdated_and_writes_nothing()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var same = await SuggestAsync(db, build, s => s);
        var versionsBefore = (await VersionsOf(db, build.Id)).Count;

        var result = await SuggestionEndpoints.Approve(same, Service(db), Approver, Ct);

        Assert.Equal("suggestionOutdated", Code(result));
        Assert.Equal(ContentSuggestionOutdatedReason.Changed, (await ReadSuggestionAsync(db, same)).OutdatedReason);
        Assert.Equal(versionsBefore, (await VersionsOf(db, build.Id)).Count);
        Assert.Equal(build.UpdatedAt, (await ReadBuildAsync(db, build.Id)).UpdatedAt, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task A_suggestion_whose_value_the_admin_set_by_hand_shows_as_outdated()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var id = await SuggestAsync(db, build, s => s with { PriceNok = 15000 });
        await EditAsync(db, build.Id, s => s with { PriceNok = 15000 });
        var versionsBefore = (await VersionsOf(db, build.Id)).Count;

        Assert.Equal("suggestionOutdated", Code(await SuggestionEndpoints.Approve(id, Service(db), Approver, Ct)));
        Assert.Equal(ContentSuggestionOutdatedReason.Changed, (await ReadSuggestionAsync(db, id)).OutdatedReason);
        Assert.Equal(versionsBefore, (await VersionsOf(db, build.Id)).Count);
    }

    [Fact]
    public async Task A_save_at_the_same_moment_leaves_a_suggestion_pending_with_a_busy_answer()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var id = await SuggestAsync(db, build, s => s with { PriceNok = 15000 });
        // Another writer records a version after every read of the newest version number, so each attempt of the
        // save sees a different number after its lock and gives up.
        await using var approving = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(db.Database.GetConnectionString())
            .AddInterceptors(new AfterEveryQueryContaining("max(", async () =>
            {
                await using var writer = postgres.NewContextOn(db);
                var next = (await writer.ContentVersions
                    .Where(v => v.EntityType == ContentEntityTypes.Build && v.EntityId == build.Id)
                    .MaxAsync(v => (int?)v.Number, Ct) ?? 0) + 1;
                writer.ContentVersions.Add(new ContentVersion
                {
                    EntityType = ContentEntityTypes.Build, EntityId = build.Id, Number = next, Action = ContentActions.Update,
                    Source = ContentSources.Admin, CreatedAt = DateTime.UtcNow, Snapshot = "{}"
                });
                await writer.SaveChangesAsync(Ct);
            }))
            .Options);

        var result = await SuggestionEndpoints.Approve(id, Service(approving), Approver, Ct);

        Assert.Equal((StatusCodes.Status409Conflict, "suggestionBusy"), (StatusOf(result), Code(result)));
        Assert.Equal(ContentSuggestionStatus.Pending, (await ReadSuggestionAsync(db, id)).Status);
        Assert.Equal(18990, (await ReadBuildAsync(db, build.Id)).PriceNok);
        Assert.DoesNotContain(await VersionsOf(db, build.Id), v => v.Summary.StartsWith("Godkjent forslag", StringComparison.Ordinal));
    }

    /// <summary>Runs <paramref name="change"/> after every query whose text contains <paramref name="text"/>.</summary>
    private sealed class AfterEveryQueryContaining(string text, Func<Task> change) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public override async ValueTask<System.Data.Common.DbDataReader> ReaderExecutedAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData eventData,
            System.Data.Common.DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(text, StringComparison.OrdinalIgnoreCase)) await change();
            return result;
        }
    }

    [Fact]
    public async Task An_old_suggestion_without_a_base_is_outdated_by_any_save_and_approved_as_a_whole()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var stale = await SuggestAsync(db, build, Cheaper(build), legacy: true);
        await EditAsync(db, build.Id, s => s with { FinnUrl = "https://www.finn.no/1" });

        Assert.Equal("suggestionOutdated", Code(await SuggestionEndpoints.Approve(stale, Service(db), Approver, Ct)));
        Assert.Equal(ContentSuggestionOutdatedReason.Changed, (await ReadSuggestionAsync(db, stale)).OutdatedReason);

        var current = await ReadBuildAsync(db, build.Id);
        var fresh = await SuggestAsync(db, build, Cheaper(build), baseUpdatedAt: current.UpdatedAt, legacy: true);
        Assert.Equal(StatusCodes.Status200OK, StatusOf(await SuggestionEndpoints.Approve(fresh, Service(db), Approver, Ct)));
        // The whole snapshot is saved, so the FINN link the admin added is gone again.
        var after = await ReadBuildAsync(db, build.Id);
        Assert.Equal((15000, null), (after.PriceNok, after.FinnUrl));
    }

    [Fact]
    public async Task Count_leaves_out_old_suggestions_the_build_has_changed_since()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var fresh = await SuggestAsync(db, build, Cheaper(build), legacy: true);
        var stale = await SuggestAsync(db, build, Cheaper(build), baseUpdatedAt: build.UpdatedAt.AddSeconds(-5), legacy: true);

        var result = Assert.IsType<Ok<SuggestionCountDto>>(await SuggestionEndpoints.Count(Service(db), Ct));

        Assert.Equal(1, result.Value!.Pending);
        Assert.Equal(ContentSuggestionStatus.Pending, (await ReadSuggestionAsync(db, fresh)).Status);
        Assert.Equal(ContentSuggestionOutdatedReason.Changed, (await ReadSuggestionAsync(db, stale)).OutdatedReason);
    }

    [Fact]
    public async Task Approve_or_reject_of_an_unknown_suggestion_is_404()
    {
        await using var db = await postgres.NewContextAsync();

        Assert.IsType<NotFound>(await SuggestionEndpoints.Approve(999, Service(db), Approver, Ct));
        Assert.IsType<NotFound>(await SuggestionEndpoints.Reject(999, Service(db), Approver, Ct));
        Assert.IsType<NotFound>(await SuggestionEndpoints.Get(999, Service(db), Ct));
    }

    [Fact]
    public async Task Count_counts_pending_suggestions_only()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        await SuggestAsync(db, build, Cheaper(build));
        await SuggestAsync(db, build, Cheaper(build));
        await SuggestAsync(db, build, Cheaper(build), ContentSuggestionStatus.Rejected, DateTime.UtcNow);
        await SuggestAsync(db, build, Cheaper(build), ContentSuggestionStatus.Outdated, DateTime.UtcNow);

        var result = Assert.IsType<Ok<SuggestionCountDto>>(await SuggestionEndpoints.Count(Service(db), Ct));

        Assert.Equal(2, result.Value!.Pending);
    }

    [Fact]
    public async Task List_filters_by_status_and_names_the_build()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var pending = await SuggestAsync(db, build, Cheaper(build));
        await SuggestAsync(db, build, Cheaper(build), ContentSuggestionStatus.Rejected, DateTime.UtcNow);

        var all = Assert.IsType<Ok<List<SuggestionDto>>>(await SuggestionEndpoints.List(Service(db), Ct)).Value!;
        var onlyPending = Assert.IsType<Ok<List<SuggestionDto>>>(
            await SuggestionEndpoints.List(Service(db), Ct, ContentSuggestionStatus.Pending)).Value!;

        Assert.Equal(2, all.Count);
        var item = Assert.Single(onlyPending);
        Assert.Equal((pending, build.Id, "Gaming-PC", build.Slug, "Claude", "Prisen er for høy", ContentSuggestionStatus.Pending),
            (item.Id, item.EntityId, item.Title, item.SlugOrAnchor, item.ClientName, item.Reason, item.Status));
        Assert.Equal(ContentEntityTypes.Build, item.EntityType);
        Assert.Equal(StatusCodes.Status400BadRequest, StatusOf(await SuggestionEndpoints.List(Service(db), Ct, "unknown")));
    }

    [Fact]
    public async Task List_filters_by_type()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var buildSuggestion = await SuggestAsync(db, build, Cheaper(build));
        // A suggestion for another kind of item with the same id is never taken for the build's.
        db.ContentSuggestions.Add(new ContentSuggestion
        {
            EntityType = ContentEntityTypes.Article, EntityId = build.Id, Snapshot = "{}", Reason = "Bedre tittel", ClientName = "Claude",
            Status = ContentSuggestionStatus.Rejected, DecidedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        var builds = Assert.IsType<Ok<List<SuggestionDto>>>(await SuggestionEndpoints.List(Service(db), Ct, type: "build")).Value!;
        var faq = Assert.IsType<Ok<List<SuggestionDto>>>(await SuggestionEndpoints.List(Service(db), Ct, type: "faq")).Value!;
        var all = Assert.IsType<Ok<List<SuggestionDto>>>(await SuggestionEndpoints.List(Service(db), Ct)).Value!;

        Assert.Equal(buildSuggestion, Assert.Single(builds).Id);
        Assert.Empty(faq);
        Assert.Equal(2, all.Count);
        Assert.Equal(StatusCodes.Status400BadRequest, StatusOf(await SuggestionEndpoints.List(Service(db), Ct, type: "page")));
    }

    [Fact]
    public async Task A_build_suggestion_stored_before_the_shared_table_survives_the_migration_and_still_approves()
    {
        await using var db = await postgres.NewContextAsync("20261220221512_AddBuildSuggestionBaseSnapshot");
        var image = await NewImageAsync(db);
        var build = await NewBuildAsync(db);
        var baseline = await CurrentAsync(db, build.Id);
        var proposed = baseline with { PriceNok = 15000, ImageIds = [image] };
        var proposedJson = JsonSerializer.Serialize(proposed, ContentVersionService.SnapshotOptions);
        var baselineJson = JsonSerializer.Serialize(baseline, ContentVersionService.SnapshotOptions);
        // The row as the old table held it, written in SQL since the model no longer has that shape.
        var id = (await db.Database.SqlQuery<int>($"""
            INSERT INTO "BuildSuggestions" ("PcBuildId", "BaseUpdatedAt", "Snapshot", "BaseSnapshot", "Reason", "Status", "ClientName", "CreatedAt")
            VALUES ({build.Id}, {build.UpdatedAt}, {proposedJson}::jsonb, {baselineJson}::jsonb, 'Prisen er for høy', 'pending', 'Claude', now())
            RETURNING "Id" AS "Value"
            """).ToListAsync(Ct)).Single();
        await db.Database.ExecuteSqlAsync(
            $"""INSERT INTO "BuildSuggestionImages" ("BuildSuggestionId", "ContentImageId") VALUES ({id}, {image})""", Ct);

        await db.Database.MigrateAsync(Ct);
        db.ChangeTracker.Clear();

        var migrated = await ReadSuggestionAsync(db, id);
        Assert.Equal((ContentEntityTypes.Build, build.Id, ContentSuggestionStatus.Pending), (migrated.EntityType, migrated.EntityId, migrated.Status));
        await using (var read = postgres.NewContextOn(db))
            Assert.Equal([image], await read.ContentSuggestionImages.Where(i => i.ContentSuggestionId == id).Select(i => i.ContentImageId).ToListAsync(Ct));
        Assert.Equal(StatusCodes.Status200OK, StatusOf(await SuggestionEndpoints.Approve(id, Service(db), Approver, Ct)));
        Assert.Equal(15000, (await ReadBuildAsync(db, build.Id)).PriceNok);
        Assert.Equal(ContentSuggestionStatus.Approved, (await ReadSuggestionAsync(db, id)).Status);
    }

    [Fact]
    public async Task Deleting_a_build_deletes_its_suggestions_and_their_unused_images()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        var other = await NewBuildAsync(db);
        var suggestedImage = await NewImageAsync(db);
        var proposed = Cheaper(build);
        proposed.ImageIds = [suggestedImage];
        await SuggestAsync(db, build, proposed);
        await SuggestAsync(db, build, Cheaper(build), ContentSuggestionStatus.Rejected, DateTime.UtcNow);
        var kept = await SuggestAsync(db, other, Cheaper(other));
        // A suggestion for another kind of item with the same id stays.
        db.ContentSuggestions.Add(new ContentSuggestion
        {
            EntityType = ContentEntityTypes.Faq, EntityId = build.Id, Snapshot = "{}", Reason = "Bedre svar", ClientName = "Claude"
        });
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        Assert.True((await CreateBuildService(db).DeleteAsync(build.Id, Admin, Ct)).Succeeded);

        await using var read = postgres.NewContextOn(db);
        Assert.False(await read.ContentSuggestions.AnyAsync(s => s.EntityType == ContentEntityTypes.Build && s.EntityId == build.Id, Ct));
        Assert.True(await read.ContentSuggestions.AnyAsync(s => s.Id == kept, Ct));
        Assert.True(await read.ContentSuggestions.AnyAsync(s => s.EntityType == ContentEntityTypes.Faq && s.EntityId == build.Id, Ct));
        Assert.False(await read.ContentImages.AnyAsync(i => i.Id == suggestedImage, Ct));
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

        var detail = Assert.IsType<Ok<SuggestionDetailDto>>(await SuggestionEndpoints.Get(id, Service(db), Ct)).Value!;

        Assert.Equal(id, detail.Suggestion.Id);
        Assert.Equal(18990, Current(detail).PriceNok);
        Assert.Equal(15000, Proposed(detail).PriceNok);
        Assert.Equal((build.Id, build.Slug, build.UpdatedAt), (Proposed(detail).Id, Proposed(detail).Slug, Proposed(detail).UpdatedAt));
        Assert.Equal("Gaming", Proposed(detail).BuildClass?.Name);
        var part = Assert.Single(Proposed(detail).Components);
        Assert.Equal(("Ryzen 9", "Ny"), (part.Name, part.Condition?.Name));
        Assert.Equal("Ny", Assert.Single(Proposed(detail).Conditions).Name);
        Assert.True(Proposed(detail).AllPartsHaveCondition);
        Assert.Equal("Gaming-PC", Proposed(detail).Translations.Single().Title);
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
        var oldId = await SuggestAsync(db, build, old, ContentSuggestionStatus.Rejected, now.AddDays(-31));
        var young = Cheaper(build);
        young.ImageIds = [youngImage];
        var youngId = await SuggestAsync(db, build, young, ContentSuggestionStatus.Approved, now.AddDays(-29));
        var pending = Cheaper(build);
        pending.ImageIds = [pendingImage];
        var pendingId = await SuggestAsync(db, build, pending, baseUpdatedAt: build.UpdatedAt);
        await db.ContentSuggestions.Where(s => s.Id == pendingId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, now.AddDays(-400)), Ct);

        var deleted = await SuggestionPrune.PruneAsync(db, CreateImageService(db), now, Ct);

        Assert.Equal(1, deleted);
        await using var read = postgres.NewContextOn(db);
        Assert.Equal([youngId, pendingId], await read.ContentSuggestions.OrderBy(s => s.Id).Select(s => s.Id).ToListAsync(Ct));
        Assert.False(await read.ContentSuggestions.AnyAsync(s => s.Id == oldId, Ct));
        Assert.False(await read.ContentImages.AnyAsync(i => i.Id == oldImage, Ct));
        Assert.True(await read.ContentImages.AnyAsync(i => i.Id == shared, Ct));
        Assert.True(await read.ContentImages.AnyAsync(i => i.Id == youngImage, Ct));
        Assert.True(await read.ContentImages.AnyAsync(i => i.Id == pendingImage, Ct));
    }

    /// <summary>A pending suggestion for a build id that does not exist, as one stored while its build was deleted.</summary>
    private static async Task<int> OrphanAsync(ApplicationDbContext db)
    {
        var orphan = new ContentSuggestion
        {
            EntityType = ContentEntityTypes.Build, EntityId = int.MaxValue, BaseUpdatedAt = DateTime.UtcNow,
            Snapshot = "{}", BaseSnapshot = "{}", Reason = "Prisen er for høy", ClientName = "Claude"
        };
        db.ContentSuggestions.Add(orphan);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        return orphan.Id;
    }

    [Fact]
    public async Task A_pending_suggestion_for_a_missing_build_is_outdated_and_not_counted()
    {
        await using var db = await postgres.NewContextAsync();
        var build = await NewBuildAsync(db);
        await SuggestAsync(db, build, Cheaper(build));
        var orphan = await OrphanAsync(db);

        var count = Assert.IsType<Ok<SuggestionCountDto>>(await SuggestionEndpoints.Count(Service(db), Ct)).Value!;

        Assert.Equal(1, count.Pending);
        var after = await ReadSuggestionAsync(db, orphan);
        Assert.Equal((ContentSuggestionStatus.Outdated, ContentSuggestionOutdatedReason.Changed), (after.Status, after.OutdatedReason));
        Assert.NotNull(after.DecidedAt);
    }

    [Fact]
    public async Task The_prune_run_marks_a_pending_suggestion_for_a_missing_build_outdated()
    {
        await using var db = await postgres.NewContextAsync();
        var orphan = await OrphanAsync(db);
        var services = new ServiceCollection();
        services.AddSingleton(db);
        services.AddSingleton(CreateImageService(db));
        services.AddScoped(_ => CreateSuggestionService(db));
        await using var provider = services.BuildServiceProvider();
        var run = new SuggestionPruneService(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            NullLogger<SuggestionPruneService>.Instance);

        await run.RunOnceAsync(Ct);

        var after = await ReadSuggestionAsync(db, orphan);
        Assert.Equal((ContentSuggestionStatus.Outdated, ContentSuggestionOutdatedReason.Changed), (after.Status, after.OutdatedReason));
    }

    // Articles and FAQ items. The rows are stored as the suggest tools store them: the item as it is now as the base
    // snapshot, and the base with the change as the proposal.

    private const string ArticleBody =
        """[{"id":"a","type":"text","visible":true,"body":"Synlig"},{"id":"h","type":"text","visible":false,"body":"Skjult"}]""";

    /// <summary>A published article. Publishing needs a cover image.</summary>
    private static async Task<ArticleAdminDto> NewArticleAsync(ApplicationDbContext db)
    {
        var input = new ArticleInput(null, true, await NewImageAsync(db),
            [new ArticleTranslationInput("no", "Om PC", "Kort", JsonDocument.Parse(ArticleBody).RootElement.Clone())]);
        var result = await CreateArticleService(db).CreateAsync(input, Admin, Ct);
        Assert.True(result.Succeeded);
        return result.Value!;
    }

    private async Task<Article> ReadArticleAsync(ApplicationDbContext db, int id)
    {
        await using var read = postgres.NewContextOn(db);
        return await read.Articles.AsNoTracking().Include(a => a.Translations).SingleAsync(a => a.Id == id, Ct);
    }

    private async Task<FaqItem> ReadFaqAsync(ApplicationDbContext db, int id)
    {
        await using var read = postgres.NewContextOn(db);
        return await read.FaqItems.AsNoTracking().Include(f => f.Translations).SingleAsync(f => f.Id == id, Ct);
    }

    private async Task<List<ContentVersion>> VersionsOf(ApplicationDbContext db, string type, int id)
    {
        await using var read = postgres.NewContextOn(db);
        return await read.ContentVersions.AsNoTracking()
            .Where(v => v.EntityType == type && v.EntityId == id)
            .OrderBy(v => v.Number).ToListAsync(Ct);
    }

    /// <summary>Stores a suggestion row for any kind of item, with the given snapshots and images.</summary>
    private static async Task<int> SuggestRowAsync(ApplicationDbContext db, string type, int id, DateTime baseUpdatedAt,
        object baseline, object proposed, params string[] imageIds)
    {
        var suggestion = new ContentSuggestion
        {
            EntityType = type,
            EntityId = id,
            BaseUpdatedAt = baseUpdatedAt,
            Snapshot = JsonSerializer.Serialize(proposed, proposed.GetType(), ContentVersionService.SnapshotOptions),
            BaseSnapshot = JsonSerializer.Serialize(baseline, baseline.GetType(), ContentVersionService.SnapshotOptions),
            Reason = "Bedre tekst",
            ClientName = "Claude",
            CreatedByUserId = "admin-1",
            Images = imageIds.Select(i => new ContentSuggestionImage { ContentImageId = i }).ToList()
        };
        db.ContentSuggestions.Add(suggestion);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        return suggestion.Id;
    }

    /// <summary>A suggestion of <paramref name="change"/> made to the article as it is now.</summary>
    private async Task<int> SuggestArticleAsync(ApplicationDbContext db, int id, Func<ArticleSnapshot, ArticleSnapshot> change,
        params string[] imageIds)
    {
        var article = await ReadArticleAsync(db, id);
        var now = ArticleService.Snapshot(article);
        return await SuggestRowAsync(db, ContentEntityTypes.Article, id, article.UpdatedAt, now, change(now), imageIds);
    }

    /// <summary>A suggestion of <paramref name="change"/> made to the FAQ item as it is now.</summary>
    private async Task<int> SuggestFaqAsync(ApplicationDbContext db, int id, Func<FaqSnapshot, FaqSnapshot> change)
    {
        var item = await ReadFaqAsync(db, id);
        var now = FaqService.Snapshot(item);
        return await SuggestRowAsync(db, ContentEntityTypes.Faq, id, item.UpdatedAt, now, change(now));
    }

    /// <summary>An admin save of <paramref name="change"/> to the article through the editor's save.</summary>
    private static async Task EditArticleAsync(ApplicationDbContext db, int id, Func<ArticleSnapshot, ArticleSnapshot> change)
    {
        var result = await CreateArticleService(db).UpdateAsync(id,
            loaded => ArticleService.ToInput(change(ArticleService.Snapshot(loaded))), Admin, false, Ct);
        Assert.True(result.Succeeded);
        db.ChangeTracker.Clear();
    }

    private static ArticleSnapshot WithNorwegian(ArticleSnapshot s, Func<ArticleSnapshotTranslation, ArticleSnapshotTranslation> change) =>
        s with { Translations = s.Translations.Select(t => t.Locale == "no" ? change(t) : t).ToList() };

    private static FaqSnapshot WithAnswer(FaqSnapshot s, string answer) =>
        s with { Translations = s.Translations.Select(t => t.Locale == "no" ? t with { Answer = answer } : t).ToList() };

    private static JsonElement SectionsJson(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static async Task<FaqAdminDto> NewFaqAsync(ApplicationDbContext db)
    {
        var result = await CreateFaqService(db).CreateAsync(
            new FaqInput($"frakt-{Guid.NewGuid():N}"[..20], true, [new FaqTranslationInput("no", "Hvor sender dere?", "Hele Norge.")]), Admin, Ct);
        Assert.True(result.Succeeded);
        return result.Value!;
    }

    [Fact]
    public async Task Approving_an_article_title_suggestion_applies_only_the_title_and_records_the_approver()
    {
        await using var db = await postgres.NewContextAsync();
        var article = await NewArticleAsync(db);
        var id = await SuggestArticleAsync(db, article.Id, s => WithNorwegian(s, t => t with { Title = "Ny tittel" }));
        await EditArticleAsync(db, article.Id, s => WithNorwegian(s, t => t with { Summary = "Eiers sammendrag" }));

        var result = await SuggestionEndpoints.Approve(id, Service(db), Approver, Ct);

        Assert.Equal(StatusCodes.Status200OK, StatusOf(result));
        var after = await ReadArticleAsync(db, article.Id);
        var no = Assert.Single(after.Translations);
        Assert.Equal(("Ny tittel", "Eiers sammendrag"), (no.Title, no.Summary));
        Assert.True(JsonElement.DeepEquals(SectionsJson(ArticleBody), SectionsJson(no.SectionsJson)));
        Assert.Equal((article.Slug, true), (after.Slug, after.Published));
        var version = (await VersionsOf(db, ContentEntityTypes.Article, article.Id)).Last();
        Assert.Equal((ContentSources.Admin, "approver-1", "Godkjent forslag fra Claude"), (version.Source, version.UserId, version.Summary));
        var suggestion = await ReadSuggestionAsync(db, id);
        Assert.Equal((ContentSuggestionStatus.Approved, "approver-1"), (suggestion.Status, suggestion.DecidedByUserId));
    }

    [Fact]
    public async Task Approving_an_article_suggestion_after_the_owner_changed_the_same_field_is_outdated_and_writes_no_version()
    {
        await using var db = await postgres.NewContextAsync();
        var article = await NewArticleAsync(db);
        var id = await SuggestArticleAsync(db, article.Id, s => WithNorwegian(s, t => t with { Title = "Ny tittel" }));
        await EditArticleAsync(db, article.Id, s => WithNorwegian(s, t => t with { Title = "Eiers tittel" }));
        var versionsBefore = (await VersionsOf(db, ContentEntityTypes.Article, article.Id)).Count;

        var result = await SuggestionEndpoints.Approve(id, Service(db), Approver, Ct);

        Assert.Equal((StatusCodes.Status409Conflict, "suggestionOutdated"), (StatusOf(result), Code(result)));
        Assert.Equal("Eiers tittel", Assert.Single((await ReadArticleAsync(db, article.Id)).Translations).Title);
        Assert.Equal(versionsBefore, (await VersionsOf(db, ContentEntityTypes.Article, article.Id)).Count);
        var suggestion = await ReadSuggestionAsync(db, id);
        Assert.Equal((ContentSuggestionStatus.Outdated, ContentSuggestionOutdatedReason.Changed), (suggestion.Status, suggestion.OutdatedReason));
    }

    [Fact]
    public async Task An_owner_change_to_a_hidden_block_makes_a_body_suggestion_outdated_and_the_hidden_block_stays()
    {
        await using var db = await postgres.NewContextAsync();
        var article = await NewArticleAsync(db);
        // The proposal carries the hidden block as it was at the base, as suggest_article_change builds it.
        const string proposedBody =
            """[{"id":"a","type":"text","visible":true,"body":"Bedre"},{"id":"h","type":"text","visible":false,"body":"Skjult"}]""";
        const string ownerBody =
            """[{"id":"a","type":"text","visible":true,"body":"Synlig"},{"id":"h","type":"text","visible":false,"body":"Eiers skjulte"}]""";
        var id = await SuggestArticleAsync(db, article.Id, s => WithNorwegian(s, t => t with { Sections = SectionsJson(proposedBody) }));
        await EditArticleAsync(db, article.Id, s => WithNorwegian(s, t => t with { Sections = SectionsJson(ownerBody) }));
        var versionsBefore = (await VersionsOf(db, ContentEntityTypes.Article, article.Id)).Count;

        var result = await SuggestionEndpoints.Approve(id, Service(db), Approver, Ct);

        Assert.Equal((StatusCodes.Status409Conflict, "suggestionOutdated"), (StatusOf(result), Code(result)));
        var no = Assert.Single((await ReadArticleAsync(db, article.Id)).Translations);
        Assert.True(JsonElement.DeepEquals(SectionsJson(ownerBody), SectionsJson(no.SectionsJson)));
        Assert.Equal(versionsBefore, (await VersionsOf(db, ContentEntityTypes.Article, article.Id)).Count);
        Assert.Equal(ContentSuggestionOutdatedReason.Changed, (await ReadSuggestionAsync(db, id)).OutdatedReason);
    }

    [Fact]
    public async Task Two_approvals_of_an_article_suggestion_at_once_apply_it_once()
    {
        await using var db = await postgres.NewContextAsync();
        var article = await NewArticleAsync(db);
        var id = await SuggestArticleAsync(db, article.Id, s => WithNorwegian(s, t => t with { Title = "Ny tittel" }));
        var versionsBefore = (await VersionsOf(db, ContentEntityTypes.Article, article.Id)).Count;
        await using var first = postgres.NewContextOn(db);
        await using var second = postgres.NewContextOn(db);

        var results = await Task.WhenAll(
            SuggestionEndpoints.Approve(id, Service(first), Approver, Ct),
            SuggestionEndpoints.Approve(id, Service(second), Approver, Ct));

        Assert.Single(results, r => StatusOf(r) == StatusCodes.Status200OK);
        Assert.Single(results, r => StatusOf(r) == StatusCodes.Status409Conflict && Code(r) == "suggestionDecided");
        Assert.Equal(versionsBefore + 1, (await VersionsOf(db, ContentEntityTypes.Article, article.Id)).Count);
        Assert.Equal(ContentSuggestionStatus.Approved, (await ReadSuggestionAsync(db, id)).Status);
    }

    [Fact]
    public async Task A_suggestion_for_an_article_the_owner_unpublished_since_still_approves_and_it_stays_a_draft()
    {
        await using var db = await postgres.NewContextAsync();
        var article = await NewArticleAsync(db);
        var id = await SuggestArticleAsync(db, article.Id, s => WithNorwegian(s, t => t with { Title = "Ny tittel" }));
        await EditArticleAsync(db, article.Id, s => s with { Published = false });

        var result = await SuggestionEndpoints.Approve(id, Service(db), Approver, Ct);

        Assert.Equal(StatusCodes.Status200OK, StatusOf(result));
        var after = await ReadArticleAsync(db, article.Id);
        Assert.Equal(("Ny tittel", false), (Assert.Single(after.Translations).Title, after.Published));
    }

    [Fact]
    public async Task Get_returns_the_proposed_article_in_the_admin_shape_next_to_the_current_one()
    {
        await using var db = await postgres.NewContextAsync();
        var article = await NewArticleAsync(db);
        var id = await SuggestArticleAsync(db, article.Id, s => WithNorwegian(s, t => t with { Title = "Ny tittel" }) with { Slug = "annen", Published = false });

        var detail = Assert.IsType<Ok<SuggestionDetailDto>>(await SuggestionEndpoints.Get(id, Service(db), Ct)).Value!;

        Assert.Equal(ContentEntityTypes.Article, detail.EntityType);
        var current = Assert.IsType<ArticleAdminDto>(detail.Current);
        var proposed = Assert.IsType<ArticleAdminDto>(detail.Proposed);
        Assert.Equal("Om PC", current.Translations.Single().Title);
        Assert.Equal("Ny tittel", proposed.Translations.Single().Title);
        Assert.Equal((article.Id, article.Slug, true), (proposed.Id, proposed.Slug, proposed.Published));
        Assert.Equal("Om PC", detail.Suggestion.Title);
    }

    [Fact]
    public async Task Deleting_an_article_deletes_its_suggestions_and_their_unused_images()
    {
        await using var db = await postgres.NewContextAsync();
        var article = await NewArticleAsync(db);
        var other = await NewArticleAsync(db);
        // A cover the suggest tool imported: only the suggestion uses it.
        var importedCover = await NewImageAsync(db);
        await SuggestArticleAsync(db, article.Id, s => s with { CoverImageId = importedCover }, importedCover);
        var kept = await SuggestArticleAsync(db, other.Id, s => WithNorwegian(s, t => t with { Title = "Annen" }));

        Assert.True((await CreateArticleService(db).DeleteAsync(article.Id, Admin, Ct)).Succeeded);

        await using var read = postgres.NewContextOn(db);
        Assert.False(await read.ContentSuggestions.AnyAsync(s => s.EntityType == ContentEntityTypes.Article && s.EntityId == article.Id, Ct));
        Assert.True(await read.ContentSuggestions.AnyAsync(s => s.Id == kept, Ct));
        Assert.False(await read.ContentImages.AnyAsync(i => i.Id == importedCover, Ct));
    }

    [Fact]
    public async Task Approving_a_faq_answer_suggestion_applies_the_answer()
    {
        await using var db = await postgres.NewContextAsync();
        var faq = await NewFaqAsync(db);
        var id = await SuggestFaqAsync(db, faq.Id, s => WithAnswer(s, "Hele Norge og Svalbard."));

        var result = await SuggestionEndpoints.Approve(id, Service(db), Approver, Ct);

        Assert.Equal(StatusCodes.Status200OK, StatusOf(result));
        var after = await ReadFaqAsync(db, faq.Id);
        Assert.Equal(("Hvor sender dere?", "Hele Norge og Svalbard."), (after.Translations.Single().Question, after.Translations.Single().Answer));
        Assert.Equal((faq.Anchor, true), (after.Anchor, after.IsPublished));
        var version = (await VersionsOf(db, ContentEntityTypes.Faq, faq.Id)).Last();
        Assert.Equal((ContentSources.Admin, "approver-1", "Godkjent forslag fra Claude"), (version.Source, version.UserId, version.Summary));
        Assert.Equal(ContentSuggestionStatus.Approved, (await ReadSuggestionAsync(db, id)).Status);
    }

    [Fact]
    public async Task Approving_a_faq_suggestion_after_the_owner_changed_the_answer_is_outdated()
    {
        await using var db = await postgres.NewContextAsync();
        var faq = await NewFaqAsync(db);
        var id = await SuggestFaqAsync(db, faq.Id, s => WithAnswer(s, "Hele Norge og Svalbard."));
        Assert.True((await CreateFaqService(db).UpdateAsync(faq.Id,
            item => FaqService.ToInput(WithAnswer(FaqService.Snapshot(item), "Bare Oslo.")), Admin, false, Ct)).Succeeded);
        db.ChangeTracker.Clear();
        var versionsBefore = (await VersionsOf(db, ContentEntityTypes.Faq, faq.Id)).Count;

        var result = await SuggestionEndpoints.Approve(id, Service(db), Approver, Ct);

        Assert.Equal((StatusCodes.Status409Conflict, "suggestionOutdated"), (StatusOf(result), Code(result)));
        Assert.Equal("Bare Oslo.", (await ReadFaqAsync(db, faq.Id)).Translations.Single().Answer);
        Assert.Equal(versionsBefore, (await VersionsOf(db, ContentEntityTypes.Faq, faq.Id)).Count);
    }

    [Fact]
    public async Task Deleting_a_faq_item_deletes_its_suggestions()
    {
        await using var db = await postgres.NewContextAsync();
        var faq = await NewFaqAsync(db);
        var other = await NewFaqAsync(db);
        await SuggestFaqAsync(db, faq.Id, s => WithAnswer(s, "Ny."));
        var kept = await SuggestFaqAsync(db, other.Id, s => WithAnswer(s, "Annen."));

        Assert.True((await CreateFaqService(db).DeleteAsync(faq.Id, Admin, Ct)).Succeeded);

        await using var read = postgres.NewContextOn(db);
        Assert.False(await read.ContentSuggestions.AnyAsync(s => s.EntityType == ContentEntityTypes.Faq && s.EntityId == faq.Id, Ct));
        Assert.True(await read.ContentSuggestions.AnyAsync(s => s.Id == kept, Ct));
    }

    public static TheoryData<int> Runs() { var d = new TheoryData<int>(); for (var i = 0; i < 50; i++) d.Add(i); return d; }

    [Theory, MemberData(nameof(Runs))]
    public async Task A_delete_while_an_approval_holds_the_article_waits_and_both_finish(int run)
    {
        await using var db = await postgres.NewContextAsync();
        var article = await NewArticleAsync(db);
        var id = await SuggestArticleAsync(db, article.Id, s => WithNorwegian(s, t => t with { Title = "Ny tittel" }));
        await using var deleting = postgres.NewContextOn(db);
        Task<ServiceResult<bool>>? delete = null;
        // The approval has locked the article and written its version, but not yet claimed the suggestion. The delete
        // starts now and the approval goes on once the delete is waiting for a lock.
        await using var approving = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(db.Database.GetConnectionString())
            .AddInterceptors(new AfterQueryContaining("INSERT INTO \"ContentVersions\"", async () =>
            {
                delete = CreateArticleService(deleting).DeleteAsync(article.Id, Admin, Ct);
                await WaitForALockWaitAsync(db);
            }))
            .Options);

        IResult approved;
        try { approved = await SuggestionEndpoints.Approve(id, Service(approving), Approver, Ct); }
        catch (Exception ex)
        {
            var state = delete == null ? "null" : delete.Status.ToString();
            string after;
            try { after = delete == null ? "none" : $"finished {(await delete.WaitAsync(TimeSpan.FromSeconds(10), Ct)).Succeeded}"; }
            catch (Exception deleteEx) { after = $"threw {deleteEx.GetType().Name}: {deleteEx.Message}"; }
            throw new InvalidOperationException($"DIAG252 run {run}: Approve threw, delete task was {state}, delete then {after}", ex);
        }
        ServiceResult<bool> deleted;
        try { deleted = await delete!; }
        catch (Exception ex) { throw new InvalidOperationException($"DIAG252 run {run}: delete threw", ex); }

        // The approval commits first. Its answer is 200, or 404 when the delete removed the suggestion before the
        // answer was read back.
        Assert.Contains(StatusOf(approved), new[] { StatusCodes.Status200OK, StatusCodes.Status404NotFound });
        Assert.True(deleted.Succeeded);
        await using var read = postgres.NewContextOn(db);
        Assert.False(await read.Articles.AnyAsync(a => a.Id == article.Id, Ct));
        Assert.False(await read.ContentSuggestions.AnyAsync(s => s.Id == id, Ct));
    }

    /// <summary>Waits until another session of the test database is waiting for a lock.</summary>
    private async Task WaitForALockWaitAsync(ApplicationDbContext db)
    {
        await using var watch = postgres.NewContextOn(db);
        for (var i = 0; i < 200; i++)
        {
            var waiting = await watch.Database.SqlQuery<int>(
                    $"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'")
                .SingleAsync(Ct);
            if (waiting > 0) return;
            await Task.Delay(50, Ct);
        }
        throw new TimeoutException("No session waited for a lock.");
    }
}
