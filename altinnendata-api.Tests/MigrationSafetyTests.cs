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

    // During a rolling update the old instance keeps serving on the new schema until the new one is ready, so a
    // migration must leave the schema usable by the previous release. A change this test rejects needs an expand and
    // contract across two releases. A migration listed here must be the contract or backfill step of one.
    private static readonly HashSet<string> ContractSteps = [];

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

    private static AlterColumnOperation Alter(bool oldNullable, bool nullable, Type? oldType = null, string? oldColumnType = null,
        object? oldDefault = null, object? newDefault = null) => new()
    {
        Table = "T", Name = "C", ClrType = typeof(string), ColumnType = "text", IsNullable = nullable, DefaultValue = newDefault,
        OldColumn = new AddColumnOperation
        {
            Table = "T", Name = "C", ClrType = oldType!, ColumnType = oldColumnType, IsNullable = oldNullable, DefaultValue = oldDefault
        }
    };

    public static TheoryData<string, MigrationOperation, bool> Operations => new()
    {
        { "drop table", new DropTableOperation { Name = "T" }, true },
        { "not null column without a default", new AddColumnOperation { Table = "T", Name = "C", ClrType = typeof(int), IsNullable = false }, true },
        { "not null column with a default", new AddColumnOperation { Table = "T", Name = "C", ClrType = typeof(int), IsNullable = false, DefaultValue = 0 }, false },
        { "nullable column", new AddColumnOperation { Table = "T", Name = "C", ClrType = typeof(int), IsNullable = true }, false },
        { "nullable to not null", Alter(oldNullable: true, nullable: false, typeof(string), "text"), true },
        { "not null column loses its default", Alter(oldNullable: false, nullable: false, typeof(string), "text", oldDefault: ""), true },
        { "not null column keeps its default", Alter(oldNullable: false, nullable: false, typeof(string), "text", oldDefault: "", newDefault: ""), false },
        { "old type not given", Alter(oldNullable: true, nullable: true), false },
        { "other type", Alter(oldNullable: true, nullable: true, typeof(int), "integer"), true },
        { "raw SQL", new SqlOperation { Sql = "UPDATE \"T\" SET \"C\" = 1" }, true }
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
