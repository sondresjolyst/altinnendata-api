using System.Text.Json;
using altinnendata_api.Features.Articles;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>Article section JSON validation. It fails closed on anything the editor does not send.</summary>
public class ArticleSectionsTests
{
    private static string Text(string extra = "") =>
        "{\"id\":\"a\",\"type\":\"text\",\"visible\":true" + extra + "}";

    private static string Image(string extra = "") =>
        "{\"id\":\"b\",\"type\":\"image\",\"visible\":true,\"imageId\":\"img1\",\"alt\":\"Alt\",\"layout\":\"standard\"" + extra + "}";

    private static string Arr(params string[] items) => "[" + string.Join(",", items) + "]";

    private static string Str(string name, int length) =>
        "," + JsonSerializer.Serialize(name) + ":\"" + new string('x', length) + "\"";

    [Fact]
    public void Valid_text_and_image_sections_pass_and_return_the_image_id()
    {
        var json = Arr(Text(",\"heading\":\"H\",\"body\":\"B\""), Image(",\"caption\":\"C\",\"text\":\"T\""));
        var result = ArticleSections.Parse(json);
        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
        Assert.Equal(["img1"], result.ImageIds);
    }

    [Fact]
    public void Empty_array_is_valid()
    {
        var result = ArticleSections.Parse("[]");
        Assert.True(result.IsValid);
        Assert.Empty(result.ImageIds);
    }

    [Fact]
    public void Image_ids_are_distinct_and_in_order()
    {
        string Img(string id) => "{\"id\":\"" + id + "x\",\"type\":\"image\",\"visible\":true,\"imageId\":\"" + id + "\",\"alt\":\"A\",\"layout\":\"full\"}";
        var result = ArticleSections.Parse(Arr(Img("b"), Img("a"), Img("b")));
        Assert.True(result.IsValid);
        Assert.Equal(["b", "a"], result.ImageIds);
    }

    [Theory]
    [InlineData("heading", 200)]
    [InlineData("body", 20000)]
    public void Text_limits_accept_the_maximum(string field, int length) =>
        Assert.True(ArticleSections.Parse(Arr(Text(Str(field, length)))).IsValid);

    [Theory]
    [InlineData("alt", 200)]
    [InlineData("caption", 300)]
    [InlineData("text", 20000)]
    public void Image_limits_accept_the_maximum(string field, int length)
    {
        var json = Arr("{\"id\":\"b\",\"type\":\"image\",\"visible\":true,\"imageId\":\"i\",\"layout\":\"left\""
            + (field == "alt" ? "" : ",\"alt\":\"A\"") + Str(field, length) + "}");
        Assert.True(ArticleSections.Parse(json).IsValid);
    }

    [Theory]
    [InlineData("overlayFull")]
    [InlineData("overlay")]
    [InlineData("full")]
    [InlineData("left")]
    [InlineData("right")]
    [InlineData("standard")]
    public void Every_layout_is_accepted(string layout) =>
        Assert.True(ArticleSections.Parse(Arr(
            "{\"id\":\"b\",\"type\":\"image\",\"visible\":false,\"imageId\":\"i\",\"alt\":\"A\",\"layout\":\"" + layout + "\"}")).IsValid);

    [Fact]
    public void Fifty_sections_pass()
    {
        var items = Enumerable.Range(0, 50).Select(i => "{\"id\":\"s" + i + "\",\"type\":\"text\",\"visible\":true}");
        Assert.True(ArticleSections.Parse(Arr(items.ToArray())).IsValid);
    }

    [Fact]
    public void Id_of_64_chars_passes()
    {
        Assert.True(ArticleSections.Parse("[{\"id\":\"" + new string('a', 64) + "\",\"type\":\"text\",\"visible\":true}]").IsValid);
    }

    [Fact]
    public void Image_id_of_32_chars_passes()
    {
        var json = "[{\"id\":\"b\",\"type\":\"image\",\"visible\":true,\"imageId\":\"" + new string('a', 32) + "\",\"alt\":\"A\",\"layout\":\"full\"}]";
        Assert.True(ArticleSections.Parse(json).IsValid);
    }

    [Fact]
    public void Null_optional_strings_are_accepted_as_absent() =>
        Assert.True(ArticleSections.Parse(Arr(Text(",\"heading\":null,\"body\":null"))).IsValid);

    public static TheoryData<string, string> Rejected()
    {
        var fiftyOne = Arr(Enumerable.Range(0, 51).Select(i => "{\"id\":\"s" + i + "\",\"type\":\"text\",\"visible\":true}").ToArray());
        return new TheoryData<string, string>
        {
            { "not json", "not json" },
            { "empty string", "" },
            { "object", "{}" },
            { "null", "null" },
            { "string", "\"x\"" },
            { "51 sections", fiftyOne },
            { "element not object", "[1]" },
            { "unknown type", "[{\"id\":\"a\",\"type\":\"hero\",\"visible\":true}]" },
            { "missing type", "[{\"id\":\"a\",\"visible\":true}]" },
            { "type not string", "[{\"id\":\"a\",\"type\":1,\"visible\":true}]" },
            { "unknown field on text", Arr(Text(",\"foo\":1")) },
            { "unknown field on image", Arr(Image(",\"foo\":1")) },
            { "image field on text", Arr(Text(",\"alt\":\"x\"")) },
            { "text field on image", Arr(Image(",\"body\":\"x\"")) },
            { "duplicate property", "[{\"id\":\"a\",\"id\":\"b\",\"type\":\"text\",\"visible\":true}]" },
            { "missing id", "[{\"type\":\"text\",\"visible\":true}]" },
            { "id not string", "[{\"id\":1,\"type\":\"text\",\"visible\":true}]" },
            { "empty id", "[{\"id\":\"\",\"type\":\"text\",\"visible\":true}]" },
            { "id 65 chars", "[{\"id\":\"" + new string('a', 65) + "\",\"type\":\"text\",\"visible\":true}]" },
            { "missing visible", "[{\"id\":\"a\",\"type\":\"text\"}]" },
            { "visible not bool", "[{\"id\":\"a\",\"type\":\"text\",\"visible\":\"yes\"}]" },
            { "heading 201", Arr(Text(Str("heading", 201))) },
            { "body 20001", Arr(Text(Str("body", 20001))) },
            { "body not string", Arr(Text(",\"body\":5")) },
            { "image without alt", "[{\"id\":\"b\",\"type\":\"image\",\"visible\":true,\"imageId\":\"i\",\"layout\":\"full\"}]" },
            { "blank alt", Arr(Image().Replace("\"alt\":\"Alt\"", "\"alt\":\"   \"")) },
            { "null alt", Arr(Image().Replace("\"alt\":\"Alt\"", "\"alt\":null")) },
            { "alt 201", Arr(Image().Replace("\"alt\":\"Alt\"", "\"alt\":\"" + new string('x', 201) + "\"")) },
            { "layout wide", Arr(Image().Replace("standard", "wide")) },
            { "missing layout", "[{\"id\":\"b\",\"type\":\"image\",\"visible\":true,\"imageId\":\"i\",\"alt\":\"A\"}]" },
            { "caption 301", Arr(Image(Str("caption", 301))) },
            { "image text 20001", Arr(Image(Str("text", 20001))) },
            { "missing imageId", "[{\"id\":\"b\",\"type\":\"image\",\"visible\":true,\"alt\":\"A\",\"layout\":\"full\"}]" },
            { "empty imageId", Arr(Image().Replace("img1", "")) },
            { "imageId 33 chars", Arr(Image().Replace("img1", new string('a', 33))) },
            { "imageId not string", Arr(Image().Replace("\"img1\"", "7")) },
        };
    }

    [Theory]
    [MemberData(nameof(Rejected))]
    public void Rejects(string name, string json)
    {
        var result = ArticleSections.Parse(json);
        Assert.False(result.IsValid, name);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void Errors_name_the_section_index()
    {
        var result = ArticleSections.Parse(Arr(Text(), Text(), "{\"id\":\"c\",\"type\":\"image\",\"visible\":true,\"imageId\":\"i\",\"layout\":\"full\"}"));
        Assert.Contains(new ArticleSectionError("Sections[2].Alt", "sections[2].alt is required"), result.Errors);
    }

    [Theory]
    [InlineData("{}", "Sections", "sections must be an array")]
    [InlineData("[", "Sections", "sections is not valid JSON")]
    [InlineData("[7]", "Sections[0]", "sections[0] must be an object")]
    [InlineData("[{\"type\":\"video\"}]", "Sections[0].Type", "sections[0].type must be text or image")]
    [InlineData("[{\"id\":\"a\",\"type\":\"text\",\"visible\":true,\"imageId\":\"x\"}]", "Sections[0].ImageId", "sections[0].imageId is not allowed on a text section")]
    [InlineData("[{\"id\":\"a\",\"type\":\"text\",\"visible\":\"yes\"}]", "Sections[0].Visible", "sections[0].visible must be true or false")]
    public void Errors_carry_the_path_of_the_field(string json, string path, string message)
    {
        var result = ArticleSections.Parse(json);
        Assert.Contains(new ArticleSectionError(path, message), result.Errors);
    }

    [Fact]
    public void A_field_error_names_the_field_in_the_api_key_style()
    {
        var result = ArticleSections.Parse(Arr(Text(), Image(Str("caption", ArticleSections.MaxCaption + 1))));
        Assert.Equal([new ArticleSectionError("Sections[1].Caption", $"sections[1].caption must be at most {ArticleSections.MaxCaption} characters")], result.Errors);
    }
}
