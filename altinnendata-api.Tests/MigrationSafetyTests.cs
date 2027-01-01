using System.Reflection;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

public class MigrationSafetyTests
{
    /// <summary>Every migration when this check came in. They are already applied, so they are not checked.</summary>
    private static readonly HashSet<string> Applied =
    [
        "20260810173239_Initial",
        "20260812072702_AddBuildGalleryAndFinnLink",
        "20260812082819_DeriveCoverFromGallery",
        "20260820172259_StructuredCompanyAddress",
        "20260820172723_ContentImageDimensions",
        "20260909170741_BuildSoldOn",
        "20260910173456_BuildClasses",
        "20260911142449_ComponentConditions",
        "20261015180257_MoveLegalPagesToAppKit",
        "20261017075212_MoveHomeContentToAppKit",
        "20261018142834_AddShopSettings",
        "20261018144345_AddOrders",
        "20261018145451_PcBuildConcurrencyToken",
        "20261018154202_AddVippsWebhooks",
        "20261019141129_OrderPendingRefund",
        "20261019192343_OrderConfirmationTermsAndShipping",
        "20261019202106_OutsideSalesMonths",
        "20261020142019_OrderRefunds",
        "20261020142833_OrderReservationEnded",
        "20261020152857_LegalPageRevisions",
        "20261020155054_OrderPayments",
        "20261022145326_AddEnquiries",
        "20261023153405_AnonymiseOrders",
        "20261024062346_AddMetaPixelId",
        "20261024090913_AddConsentRecords",
        "20261114130115_AddTikTokPixelId",
        "20261114150331_AddServerPurchaseEvents",
        "20261123190000_ResetNotFoundPaymentStates",
        "20261206071937_AddGoogleAnalyticsId",
        "20261218214617_AddArticles",
        "20261219121253_AddFaq",
        "20261219203324_AddPartTranslations",
        "20261220082823_AddContentVersions",
        "20261220082835_AddMcpAuthorization",
        "20261220131937_AddPageSectionsKey",
        "20261220191329_AddBuildSuggestions",
        "20261220221512_AddBuildSuggestionBaseSnapshot",
        "20261221173407_GeneralizeSuggestions",
        "20261222091558_AddOrderVatRate",
        "20261223140312_TrackPageSectionImages",
        "20261224133231_AddOrderNotices",
        "20261228104453_AddCompanyCountry",
        "20261231111532_ManufacturerNameIgnoresCase",
        "20261231150505_AddGoogleAnalyticsPurchaseEvents",
        "20261231192823_AddEnquiryReferralSource"
    ];

    // The previous release runs on the migrated schema in two cases: it keeps serving during a rolling update until
    // the new instance is ready, and a helm rollback starts the previous image without undoing the migrations. A
    // change this test rejects needs an expand and contract across two releases. A migration listed here is the
    // contract or backfill step of one, or a change checked by hand to keep the previous release working. The reason
    // stands above each entry.
    private static readonly HashSet<string> ContractSteps =
    [
        // Deletes repeated renditions and swaps the image index for a unique one led by the same column. The previous
        // release catches a failed rendition write and serves a stand-in rendition or the original.
        "20270101110638_UniqueContentImageVariantWidth",
        // Replaces the part name index under its old name, which the previous release maps to its duplicate answer.
        "20270101122748_PartNameIgnoresCase",
        // Replaces the manufacturer name index under its old name. The release before it, with the pg_c_utf8 check from
        // the previous PR, finds the existing manufacturer before the index refuses an insert.
        "20270101173719_ManufacturerNameUnicodeFold"
    ];

    private static IReadOnlyList<(string Id, Migration Migration)> Migrations() =>
        typeof(ApplicationDbContext).Assembly.GetTypes()
            .Where(t => typeof(Migration).IsAssignableFrom(t) && !t.IsAbstract && t.GetCustomAttribute<MigrationAttribute>() != null)
            .Select(t => (t.GetCustomAttribute<MigrationAttribute>()!.Id, (Migration)Activator.CreateInstance(t)!))
            .ToList();

    [Fact]
    public void NewMigrations_KeepTheSchemaUsableByThePreviousRelease()
    {
        var migrations = Migrations();
        Assert.NotEmpty(Applied);
        Assert.Subset(migrations.Select(m => m.Id).ToHashSet(), Applied);

        var breaking = migrations
            .Where(m => !Applied.Contains(m.Id) && !ContractSteps.Contains(m.Id))
            .SelectMany(m => m.Migration.UpOperations.Select(op => Breaks(op) is { } what ? $"{m.Id}: {what}" : null))
            .OfType<string>()
            .ToList();

        Assert.Empty(breaking);
    }

    private static AddColumnOperation Add(bool nullable, object? defaultValue = null, string? defaultSql = null, string? computedSql = null) => new()
    {
        Table = "T", Name = "C", ClrType = typeof(int), IsNullable = nullable,
        DefaultValue = defaultValue, DefaultValueSql = defaultSql, ComputedColumnSql = computedSql
    };

    /// <summary>A text column altered without a change. <paramref name="change"/> sets what differs.</summary>
    private static AlterColumnOperation Alter(Action<AlterColumnOperation>? change = null)
    {
        var op = new AlterColumnOperation
        {
            Table = "T", Name = "C", ClrType = typeof(string), ColumnType = "text", IsNullable = true,
            OldColumn = new AddColumnOperation { Table = "T", Name = "C", ClrType = typeof(string), ColumnType = "text", IsNullable = true }
        };
        change?.Invoke(op);
        return op;
    }

    public static TheoryData<string, MigrationOperation, bool> Operations => new()
    {
        { "drop table", new DropTableOperation { Name = "T" }, true },
        { "drop column", new DropColumnOperation { Table = "T", Name = "C" }, true },
        { "rename table", new RenameTableOperation { Name = "T", NewName = "U" }, true },
        { "rename column", new RenameColumnOperation { Table = "T", Name = "C", NewName = "D" }, true },
        { "rename index", new RenameIndexOperation { Table = "T", Name = "I", NewName = "J" }, true },
        { "drop index", new DropIndexOperation { Table = "T", Name = "I" }, true },
        { "drop primary key", new DropPrimaryKeyOperation { Table = "T", Name = "PK" }, true },
        { "drop unique constraint", new DropUniqueConstraintOperation { Table = "T", Name = "AK" }, true },
        { "not null column without a default", Add(nullable: false), true },
        { "not null column with a default value", Add(nullable: false, defaultValue: 0), false },
        { "not null column with a default SQL", Add(nullable: false, defaultSql: "0"), false },
        { "not null computed column", Add(nullable: false, computedSql: "1"), false },
        { "nullable column", Add(nullable: true), false },
        { "unchanged column", Alter(), false },
        { "nullable to not null", Alter(o => o.IsNullable = false), true },
        { "not null column loses its default value", Alter(o => { o.IsNullable = false; o.OldColumn.IsNullable = false; o.OldColumn.DefaultValue = ""; }), true },
        { "not null column loses its default SQL", Alter(o => { o.IsNullable = false; o.OldColumn.IsNullable = false; o.OldColumn.DefaultValueSql = "''"; }), true },
        { "not null column keeps its default", Alter(o => { o.IsNullable = false; o.OldColumn.IsNullable = false; o.OldColumn.DefaultValue = ""; o.DefaultValue = ""; }), false },
        { "other CLR type", Alter(o => o.OldColumn.ClrType = typeof(int)), true },
        { "old CLR type not given", Alter(o => o.OldColumn.ClrType = null!), false },
        { "other column type", Alter(o => o.OldColumn.ColumnType = "character varying(40)"), true },
        { "old column type not given", Alter(o => o.OldColumn.ColumnType = null), false },
        { "shorter max length", Alter(o => { o.OldColumn.MaxLength = 80; o.MaxLength = 40; }), true },
        { "max length on a column that had none", Alter(o => o.MaxLength = 40), true },
        { "longer max length", Alter(o => { o.OldColumn.MaxLength = 40; o.MaxLength = 80; }), false },
        { "check constraint", new AddCheckConstraintOperation { Table = "T", Name = "CK", Sql = "\"C\" > 0" }, true },
        { "raw SQL", new SqlOperation { Sql = "UPDATE \"T\" SET \"C\" = 1" }, true },
        { "new table", new CreateTableOperation { Name = "T" }, false },
        { "new index", new CreateIndexOperation { Table = "T", Name = "I", Columns = ["C"] }, false }
    };

    [Theory]
    [MemberData(nameof(Operations))]
    public void TheRules_FlagWhatThePreviousReleaseCannotRunOn(string what, MigrationOperation op, bool breaks)
    {
        Assert.True(breaks == Breaks(op) is not null, what);
    }

    private static string? Breaks(MigrationOperation op) => op switch
    {
        DropTableOperation o => $"drops table {o.Name}",
        DropColumnOperation o => $"drops column {o.Table}.{o.Name}",
        RenameTableOperation o => $"renames table {o.Name} to {o.NewName}",
        RenameColumnOperation o => $"renames column {o.Table}.{o.Name} to {o.NewName}",
        RenameIndexOperation o => $"renames index {o.Name} to {o.NewName}",
        DropIndexOperation o => $"drops index {o.Name}",
        DropPrimaryKeyOperation o => $"drops primary key {o.Name}",
        DropUniqueConstraintOperation o => $"drops unique constraint {o.Name}",
        AddColumnOperation o when !o.IsNullable && o.DefaultValue == null && o.DefaultValueSql == null && o.ComputedColumnSql == null =>
            $"adds not null column {o.Table}.{o.Name} without a default",
        AlterColumnOperation o when Narrows(o) is { } how => $"alters column {o.Table}.{o.Name}: {how}",
        AddCheckConstraintOperation o => $"adds check constraint {o.Name}",
        SqlOperation o => $"runs SQL: {o.Sql}",
        _ => null
    };

    private static string? Narrows(AlterColumnOperation o)
    {
        var old = o.OldColumn;
        if (old.IsNullable && !o.IsNullable) return "nullable to not null";
        if (!o.IsNullable && ((old.DefaultValue != null && o.DefaultValue == null) || (old.DefaultValueSql != null && o.DefaultValueSql == null)))
            return "not null without its default";
        if (o.ClrType != null && old.ClrType != null && o.ClrType != old.ClrType) return $"type {old.ClrType.Name} to {o.ClrType.Name}";
        if (o.ColumnType != null && old.ColumnType != null && !string.Equals(o.ColumnType, old.ColumnType, StringComparison.OrdinalIgnoreCase))
            return $"column type {old.ColumnType} to {o.ColumnType}";
        if (o.MaxLength is { } length && (old.MaxLength is null || length < old.MaxLength)) return $"max length {old.MaxLength} to {length}";
        return null;
    }
}
