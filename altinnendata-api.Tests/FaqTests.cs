using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Faq;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The input rules for a FAQ item: anchor, locales and the length of question and answer.</summary>
public class FaqValidatorTests
{
    private static readonly FaqInputValidator Validator = new();

    private static FaqTranslationInput Tr(string locale = "no", string question = "Spørsmål?", string answer = "Svar.") =>
        new(locale, question, answer);

    private static FaqInput Input(string anchor = "sporsmal", params FaqTranslationInput[] translations) =>
        new(anchor, true, translations.Length == 0 ? [Tr()] : translations.ToList());

    private static IDictionary<string, string[]> Errors(FaqInput input) => Validator.Validate(input).ToDictionary();

    [Fact]
    public void A_norwegian_item_is_valid() => Assert.True(Validator.Validate(Input()).IsValid);

    [Fact]
    public void English_is_optional_but_accepted() =>
        Assert.True(Validator.Validate(Input("a", Tr(), Tr("en", "Question?", "Answer."))).IsValid);

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("Store-Bokstaver")]
    [InlineData("med mellomrom")]
    [InlineData("æøå")]
    [InlineData("under_strek")]
    [InlineData("-")]
    [InlineData("---")]
    [InlineData("-a")]
    [InlineData("a-")]
    [InlineData("main")]
    public void A_bad_anchor_is_refused(string anchor) => Assert.Contains("Anchor", Errors(Input(anchor)).Keys);

    [Theory]
    [InlineData("a")]
    [InlineData("a-b")]
    [InlineData("nesten-ny")]
    [InlineData("main-sporsmal")]
    public void A_good_anchor_is_accepted(string anchor) => Assert.True(Validator.Validate(Input(anchor)).IsValid);

    [Fact]
    public void The_reserved_main_anchor_is_refused_with_its_own_message() =>
        Assert.Equal(["The anchor \"main\" is reserved by the page layout. Choose another."], Assert.Contains("Anchor", Errors(Input("main"))));

    [Fact]
    public void A_missing_anchor_is_refused() => Assert.Contains("Anchor", Errors(Input(null!)).Keys);

    [Fact]
    public void An_anchor_over_80_characters_is_refused()
    {
        Assert.True(Validator.Validate(Input(new string('a', 80))).IsValid);
        Assert.Contains("Anchor", Errors(Input(new string('a', 81))).Keys);
    }

    [Fact]
    public void Missing_norwegian_translation_is_refused() =>
        Assert.Contains("Translations", Errors(Input("a", Tr("en"))).Keys);

    [Fact]
    public void No_translations_is_refused() =>
        Assert.Contains("Translations", Errors(new FaqInput("a", false, [])).Keys);

    [Fact]
    public void Duplicate_locale_is_refused() =>
        Assert.Contains("Translations", Errors(Input("a", Tr(), Tr("NO"))).Keys);

    [Fact]
    public void Unsupported_locale_is_refused() =>
        Assert.Contains("Translations[1].Locale", Errors(Input("a", Tr(), Tr("de"))).Keys);

    [Fact]
    public void Blank_question_and_answer_are_refused()
    {
        var errors = Errors(Input("a", Tr(), Tr("en", " ", "")));

        Assert.Contains("Translations[1].Question", errors.Keys);
        Assert.Contains("Translations[1].Answer", errors.Keys);
    }

    [Fact]
    public void Question_over_200_and_answer_over_4000_are_refused()
    {
        Assert.True(Validator.Validate(Input("a", Tr(question: new string('q', 200), answer: new string('a', 4000)))).IsValid);

        var errors = Errors(Input("a", Tr(question: new string('q', 201), answer: new string('a', 4001))));

        Assert.Contains("Translations[0].Question", errors.Keys);
        Assert.Contains("Translations[0].Answer", errors.Keys);
    }
}

/// <summary>The FAQ on Postgres: the seeded item, the public list, admin saves and the order endpoint.</summary>
[Collection("postgres")]
public class FaqTests(PostgresDatabase postgres) : TestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FaqTranslationInput No(string question = "Hvor sender dere?", string answer = "Hele Norge.") => new("no", question, answer);

    private static FaqTranslationInput En(string question = "Where do you ship?", string answer = "All of Norway.") => new("en", question, answer);

    private static FaqInput Item(string anchor, bool published = true, params FaqTranslationInput[] translations) =>
        new(anchor, published, translations.Length == 0 ? [No()] : translations.ToList());

    private static int StatusOf(IResult result) => Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode!.Value;

    private static async Task<FaqAdminDto> CreateAsync(ApplicationDbContext db, FaqInput input) =>
        Assert.IsType<Created<FaqAdminDto>>(await FaqCommands.Create(input, CreateFaqService(db), AdminUser, Ct)).Value!;

    private static async Task<List<FaqPublicDto>> PublicAsync(ApplicationDbContext db, string? locale) =>
        Assert.IsType<Ok<List<FaqPublicDto>>>(await FaqQueries.GetPublished(db, Ct, locale)).Value!;

    private static async Task<List<FaqAdminDto>> AdminAsync(ApplicationDbContext db) =>
        Assert.IsType<Ok<List<FaqAdminDto>>>(await FaqQueries.GetAdmin(db, Ct)).Value!;

    [Fact]
    public async Task The_migration_seeds_the_nesten_ny_item_in_both_locales()
    {
        await using var db = await postgres.NewContextAsync();

        var item = Assert.Single(await AdminAsync(db));

        Assert.Equal("nesten-ny", item.Anchor);
        Assert.Equal(0, item.SortOrder);
        Assert.True(item.IsPublished);
        Assert.Equal(["no", "en"], item.Translations.Select(t => t.Locale));
        Assert.Equal("Hva betyr «Nesten Ny»?", item.Translations[0].Question);
        Assert.Equal(
            "«Nesten Ny» betyr at maskinen er bygget av en blanding av nye deler, brukte deler og B-vare (returnerte demovarer fra butikk). På siden til hver maskin står det ved hver del om den er Ny, Brukt eller B-vare. Alle maskiner er montert, testet og satt opp av oss før salg.",
            item.Translations[0].Answer);
        Assert.Equal("What does \"Nesten Ny\" (almost new) mean?", item.Translations[1].Question);
        Assert.Equal(
            "\"Nesten Ny\" means the PC is built from a mix of new parts, used parts and B-vare, meaning returned demo goods from shops. Each PC's page says next to every part whether it's new, used or B-vare. We assemble, test and set up every PC before it's sold.",
            item.Translations[1].Answer);
    }

    [Fact]
    public async Task The_migration_rolls_back_and_seeds_once_when_applied_again()
    {
        await using var db = await postgres.NewContextAsync();
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync("20261218214617_AddArticles", cancellationToken: Ct);

        Assert.Empty(await FaqTablesAsync(db));

        await migrator.MigrateAsync(cancellationToken: Ct);

        Assert.Equal(["FaqItemTranslations", "FaqItems"], await FaqTablesAsync(db));
        Assert.Equal("nesten-ny", Assert.Single(await AdminAsync(db)).Anchor);
        Assert.Equal(2, await db.FaqItemTranslations.CountAsync(Ct));
    }

    private static Task<List<string>> FaqTablesAsync(ApplicationDbContext db) =>
        db.Database.SqlQueryRaw<string>(
                """SELECT table_name AS "Value" FROM information_schema.tables WHERE table_schema = 'public' AND table_name LIKE 'Faq%' ORDER BY table_name""")
            .ToListAsync(Ct);

    [Fact]
    public async Task The_public_list_has_published_items_in_the_locale_in_order()
    {
        await using var db = await postgres.NewContextAsync();
        var shipping = await CreateAsync(db, Item("frakt", true, No("Frakt?"), En("Shipping?")));
        await CreateAsync(db, Item("utkast", false, No("Utkast?"), En("Draft?")));
        var norwegian = await CreateAsync(db, Item("bare-norsk", true, No("Bare norsk?")));

        var no = await PublicAsync(db, "no");
        var en = await PublicAsync(db, "en");

        Assert.Equal(["nesten-ny", "frakt", "bare-norsk"], no.Select(f => f.Anchor));
        Assert.Equal(["Hva betyr «Nesten Ny»?", "Frakt?", "Bare norsk?"], no.Select(f => f.Question));
        Assert.Equal(["nesten-ny", "frakt"], en.Select(f => f.Anchor));
        Assert.Equal("Shipping?", en[1].Question);
        Assert.Equal(shipping.Id, en[1].Id);
        Assert.Equal(norwegian.Id, no[2].Id);
    }

    [Fact]
    public async Task The_public_list_defaults_to_norwegian_and_ignores_case()
    {
        await using var db = await postgres.NewContextAsync();

        Assert.Equal("Hva betyr «Nesten Ny»?", Assert.Single(await PublicAsync(db, null)).Question);
        Assert.Equal("What does \"Nesten Ny\" (almost new) mean?", Assert.Single(await PublicAsync(db, "EN")).Question);
    }

    [Theory]
    [InlineData("de")]
    [InlineData("nb-NO")]
    [InlineData("")]
    public async Task An_unknown_locale_is_refused(string locale)
    {
        await using var db = await postgres.NewContextAsync();

        var problem = Assert.IsType<ValidationProblem>(await FaqQueries.GetPublished(db, Ct, locale));

        Assert.Contains("locale", problem.ProblemDetails.Errors.Keys);
    }

    [Fact]
    public async Task Create_puts_the_item_last_and_trims_the_text()
    {
        await using var db = await postgres.NewContextAsync();

        var first = await CreateAsync(db, Item(" frakt ", true, No("  Frakt?  ", "Linje en.\r\n\r\nLinje to.  ")));
        var second = await CreateAsync(db, Item("retur"));

        Assert.Equal("frakt", first.Anchor);
        Assert.Equal(1, first.SortOrder);
        Assert.Equal(2, second.SortOrder);
        Assert.Equal("Frakt?", first.Translations[0].Question);
        Assert.Equal("Linje en.\n\nLinje to.", first.Translations[0].Answer);
    }

    [Fact]
    public async Task Create_starts_at_zero_when_there_are_no_items()
    {
        await using var db = await postgres.NewContextAsync();
        await db.FaqItems.ExecuteDeleteAsync(Ct);

        Assert.Equal(0, (await CreateAsync(db, Item("frakt"))).SortOrder);
    }

    [Fact]
    public async Task Create_with_a_taken_anchor_is_a_conflict()
    {
        await using var db = await postgres.NewContextAsync();

        Assert.Equal(StatusCodes.Status409Conflict, StatusOf(await FaqCommands.Create(Item("nesten-ny"), CreateFaqService(db), AdminUser, Ct)));
    }

    [Fact]
    public async Task Update_changes_text_anchor_and_publish_state_and_drops_a_removed_locale()
    {
        await using var db = await postgres.NewContextAsync();
        var created = await CreateAsync(db, Item("frakt", true, No(), En()));

        var result = await FaqCommands.Update(created.Id, Item("levering", false, No("Levering?", "Med post.")), CreateFaqService(db), AdminUser, Ct);

        var updated = Assert.IsType<Ok<FaqAdminDto>>(result).Value!;
        Assert.Equal("levering", updated.Anchor);
        Assert.False(updated.IsPublished);
        Assert.Equal(created.SortOrder, updated.SortOrder);
        var translation = Assert.Single(updated.Translations);
        Assert.Equal(("no", "Levering?", "Med post."), (translation.Locale, translation.Question, translation.Answer));
        Assert.True(updated.UpdatedAt >= created.UpdatedAt);
    }

    [Fact]
    public async Task Update_from_a_form_loaded_before_another_save_is_refused_and_changes_nothing()
    {
        await using var db = await postgres.NewContextAsync();
        var created = await CreateAsync(db, Item("frakt"));
        // An approved suggestion or another tab saves after the form was loaded.
        Assert.IsType<Ok<FaqAdminDto>>(await FaqCommands.Update(created.Id, Item("frakt", true, No("Godkjent?")), CreateFaqService(db), AdminUser, Ct));

        var result = await FaqCommands.Update(created.Id,
            Item("frakt", true, No("Gammelt skjema?")) with { ExpectedUpdatedAt = created.UpdatedAt }, CreateFaqService(db), AdminUser, Ct);

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);
        Assert.Equal("faqChanged", problem.ProblemDetails.Extensions["code"]);
        Assert.Equal("The question was changed by someone else. Reload the page and try again.", problem.ProblemDetails.Detail);
        Assert.Equal("Godkjent?", Assert.Single(Assert.Single(await AdminAsync(db), f => f.Id == created.Id).Translations).Question);
    }

    [Fact]
    public async Task Update_from_a_form_loaded_after_the_last_save_succeeds()
    {
        await using var db = await postgres.NewContextAsync();
        var created = await CreateAsync(db, Item("frakt"));
        var saved = Assert.IsType<Ok<FaqAdminDto>>(await FaqCommands.Update(created.Id, Item("frakt", true, No("Andre?")), CreateFaqService(db), AdminUser, Ct)).Value!;

        var result = await FaqCommands.Update(created.Id,
            Item("frakt", true, No("Tredje?")) with { ExpectedUpdatedAt = saved.UpdatedAt }, CreateFaqService(db), AdminUser, Ct);

        Assert.Equal("Tredje?", Assert.Single(Assert.IsType<Ok<FaqAdminDto>>(result).Value!.Translations).Question);
    }

    [Fact]
    public async Task Update_to_another_items_anchor_is_a_conflict()
    {
        await using var db = await postgres.NewContextAsync();
        var created = await CreateAsync(db, Item("frakt"));

        Assert.Equal(StatusCodes.Status409Conflict, StatusOf(await FaqCommands.Update(created.Id, Item("nesten-ny"), CreateFaqService(db), AdminUser, Ct)));
    }

    [Fact]
    public async Task Update_and_delete_of_a_missing_item_are_404()
    {
        await using var db = await postgres.NewContextAsync();

        Assert.Equal(StatusCodes.Status404NotFound, StatusOf(await FaqCommands.Update(9999, Item("frakt"), CreateFaqService(db), AdminUser, Ct)));
        Assert.Equal(StatusCodes.Status404NotFound, StatusOf(await FaqCommands.Delete(9999, CreateFaqService(db), AdminUser, Ct)));
    }

    [Fact]
    public async Task Delete_removes_the_item_and_its_translations()
    {
        await using var db = await postgres.NewContextAsync();
        var created = await CreateAsync(db, Item("frakt", true, No(), En()));

        Assert.IsType<NoContent>(await FaqCommands.Delete(created.Id, CreateFaqService(db), AdminUser, Ct));

        Assert.False(await db.FaqItems.AnyAsync(f => f.Id == created.Id, Ct));
        Assert.False(await db.FaqItemTranslations.AnyAsync(t => t.FaqItemId == created.Id, Ct));
    }

    [Fact]
    public async Task Reorder_sets_the_order_by_position()
    {
        await using var db = await postgres.NewContextAsync();
        var seeded = Assert.Single(await AdminAsync(db));
        var a = await CreateAsync(db, Item("a"));
        var b = await CreateAsync(db, Item("b"));

        var result = await FaqCommands.Reorder(new FaqOrderInput([b.Id, seeded.Id, a.Id]), db, Ct);

        var list = Assert.IsType<Ok<List<FaqAdminDto>>>(result).Value!;
        Assert.Equal(["b", "nesten-ny", "a"], list.Select(f => f.Anchor));
        Assert.Equal([0, 1, 2], list.Select(f => f.SortOrder));
        Assert.Equal(["b", "nesten-ny", "a"], (await PublicAsync(db, "no")).Select(f => f.Anchor));
    }

    public static TheoryData<string> BadOrders => ["missing", "duplicate", "unknown", "null", "same-id-twice"];

    [Theory]
    [MemberData(nameof(BadOrders))]
    public async Task Reorder_without_every_id_exactly_once_is_refused(string kind)
    {
        await using var db = await postgres.NewContextAsync();
        var seeded = Assert.Single(await AdminAsync(db));
        var a = await CreateAsync(db, Item("a"));
        List<int>? ids = kind switch
        {
            // Two ids for two items, so only the check for repeats refuses it.
            "same-id-twice" => [a.Id, a.Id],
            "missing" => [a.Id],
            "duplicate" => [a.Id, a.Id, seeded.Id],
            "unknown" => [a.Id, seeded.Id + a.Id + 1000],
            _ => null
        };

        var problem = Assert.IsType<ValidationProblem>(await FaqCommands.Reorder(new FaqOrderInput(ids!), db, Ct));

        Assert.Contains("Ids", problem.ProblemDetails.Errors.Keys);
        Assert.Equal(["nesten-ny", "a"], (await AdminAsync(db)).Select(f => f.Anchor));
    }

    [Fact]
    public async Task Update_of_an_item_deleted_right_after_its_commit_is_404()
    {
        await using var db = await postgres.NewContextAsync();
        var created = await CreateAsync(db, Item("a"));
        await using var updating = AfterCommit.On(db, async () =>
        {
            await using var deleting = postgres.NewContextOn(db);
            Assert.True((await CreateFaqService(deleting).DeleteAsync(created.Id, ChangeSource.FromAdmin(AdminUser), Ct)).Succeeded);
        });

        var result = await FaqCommands.Update(created.Id, Item("a", published: false), CreateFaqService(updating), AdminUser, Ct);

        Assert.IsType<NotFound>(result);
    }
}
