using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The catalog write tools through <c>/mcp</c> with a real write token.</summary>
[Collection("postgres")]
public class McpCatalogToolTests(McpToolHost host) : IClassFixture<McpToolHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..20];

    private async Task<int> CategoryIdAsync()
    {
        await using var db = host.NewDb();
        return await db.ComponentCategories.OrderBy(c => c.SortOrder).Select(c => c.Id).FirstAsync(Ct);
    }

    private async Task<int> ManufacturerAsync(string name)
    {
        var json = Json(await CallAsync("add_manufacturer", new() { ["name"] = name }));
        return json.GetProperty("id").GetInt32();
    }

    [Fact]
    public async Task Add_manufacturer_creates_one_and_returns_its_id()
    {
        var name = Unique("Mfr");

        var json = Json(await CallAsync("add_manufacturer", new() { ["name"] = $"  {name}  " }));

        Assert.False(json.GetProperty("existing").GetBoolean());
        Assert.Equal(name, json.GetProperty("name").GetString());
        await using var db = host.NewDb();
        Assert.Equal(name, (await db.ComponentManufacturers.SingleAsync(m => m.Id == json.GetProperty("id").GetInt32(), Ct)).Name);
    }

    [Fact]
    public async Task Add_manufacturer_returns_the_existing_one_for_a_name_in_any_case()
    {
        var name = Unique("Mfr");
        var first = Json(await CallAsync("add_manufacturer", new() { ["name"] = name }));

        var again = Json(await CallAsync("add_manufacturer", new() { ["name"] = name.ToUpperInvariant() }));

        Assert.True(again.GetProperty("existing").GetBoolean());
        Assert.Equal(first.GetProperty("id").GetInt32(), again.GetProperty("id").GetInt32());
        await using var db = host.NewDb();
        Assert.Equal(1, await db.ComponentManufacturers.CountAsync(m => m.Name.ToLower() == name.ToLower(), Ct));
    }

    [Fact]
    public async Task Add_manufacturer_keeps_the_admin_limit_of_80_characters()
    {
        Assert.Contains("80", Error(await CallAsync("add_manufacturer", new() { ["name"] = new string('a', 81) })));
        Json(await CallAsync("add_manufacturer", new() { ["name"] = Unique("Ok") + new string('b', 60) }));
        Error(await CallAsync("add_manufacturer", new() { ["name"] = "  " }));
    }

    [Fact]
    public async Task Add_catalog_part_creates_a_part_with_category_manufacturer_details_and_translations()
    {
        var categoryId = await CategoryIdAsync();
        var manufacturerId = await ManufacturerAsync(Unique("Mfr"));
        var name = Unique("Part");

        var json = Json(await CallAsync("add_catalog_part", new()
        {
            ["categoryId"] = categoryId,
            ["manufacturerId"] = manufacturerId,
            ["name"] = $" {name} ",
            ["details"] = "32 GB DDR5",
            ["translations"] = new[] { new { locale = "en", name = name + " en", details = "32 GB DDR5 en" } },
        }));

        Assert.False(json.GetProperty("existing").GetBoolean());
        await using var db = host.NewDb();
        var part = await db.ComponentParts.Include(p => p.Translations).SingleAsync(p => p.Id == json.GetProperty("id").GetInt32(), Ct);
        Assert.Equal(categoryId, part.CategoryId);
        Assert.Equal(manufacturerId, part.ManufacturerId);
        Assert.Equal(name, part.Name);
        Assert.Equal("32 GB DDR5", part.Details);
        var en = Assert.Single(part.Translations);
        Assert.Equal(("en", name + " en", "32 GB DDR5 en"), (en.Locale, en.Name, en.Details));
    }

    [Fact]
    public async Task Add_catalog_part_without_a_manufacturer_is_allowed_and_matches_only_other_parts_without_one()
    {
        var categoryId = await CategoryIdAsync();
        var manufacturerId = await ManufacturerAsync(Unique("Mfr"));
        var name = Unique("Part");

        var bare = Json(await CallAsync("add_catalog_part", new() { ["categoryId"] = categoryId, ["name"] = name }));
        var withMaker = Json(await CallAsync("add_catalog_part", new() { ["categoryId"] = categoryId, ["name"] = name, ["manufacturerId"] = manufacturerId }));
        var bareAgain = Json(await CallAsync("add_catalog_part", new() { ["categoryId"] = categoryId, ["name"] = name }));

        Assert.False(bare.GetProperty("existing").GetBoolean());
        Assert.False(withMaker.GetProperty("existing").GetBoolean());
        Assert.NotEqual(bare.GetProperty("id").GetInt32(), withMaker.GetProperty("id").GetInt32());
        Assert.True(bareAgain.GetProperty("existing").GetBoolean());
        Assert.Equal(bare.GetProperty("id").GetInt32(), bareAgain.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task Add_catalog_part_returns_the_existing_part_for_the_same_category_manufacturer_and_name_in_any_case()
    {
        var categoryId = await CategoryIdAsync();
        var manufacturerId = await ManufacturerAsync(Unique("Mfr"));
        var name = Unique("Part");
        var first = Json(await CallAsync("add_catalog_part", new() { ["categoryId"] = categoryId, ["manufacturerId"] = manufacturerId, ["name"] = name }));

        var again = Json(await CallAsync("add_catalog_part", new() { ["categoryId"] = categoryId, ["manufacturerId"] = manufacturerId, ["name"] = name.ToUpperInvariant() }));

        Assert.True(again.GetProperty("existing").GetBoolean());
        Assert.Equal(first.GetProperty("id").GetInt32(), again.GetProperty("id").GetInt32());
        await using var db = host.NewDb();
        Assert.Equal(1, await db.ComponentParts.CountAsync(p => p.ManufacturerId == manufacturerId && p.Name.ToLower() == name.ToLower(), Ct));
    }

    [Fact]
    public async Task Add_catalog_part_names_an_unknown_category_or_manufacturer()
    {
        var categoryId = await CategoryIdAsync();

        Assert.Contains("Unknown category", Error(await CallAsync("add_catalog_part", new() { ["categoryId"] = 999_999, ["name"] = "X" })));
        Assert.Contains("Unknown manufacturer", Error(await CallAsync("add_catalog_part", new() { ["categoryId"] = categoryId, ["manufacturerId"] = 999_999, ["name"] = "X" })));
    }

    [Fact]
    public async Task Add_catalog_part_keeps_the_admin_limits()
    {
        var categoryId = await CategoryIdAsync();

        Assert.Contains("160", Error(await CallAsync("add_catalog_part", new() { ["categoryId"] = categoryId, ["name"] = new string('a', 161) })));
        Assert.Contains("300", Error(await CallAsync("add_catalog_part", new() { ["categoryId"] = categoryId, ["name"] = "Ok", ["details"] = new string('a', 301) })));
        Error(await CallAsync("add_catalog_part", new() { ["categoryId"] = categoryId, ["name"] = "Ok", ["translations"] = new[] { new { locale = "no", name = "Ok" } } }));
        Error(await CallAsync("add_catalog_part", new() { ["categoryId"] = categoryId, ["name"] = "" }));
        Json(await CallAsync("add_catalog_part", new() { ["categoryId"] = categoryId, ["name"] = Unique("L") + new string('b', 140), ["details"] = new string('c', 300) }));
    }
}
