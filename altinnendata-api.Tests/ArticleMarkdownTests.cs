using altinnendata_api.Features.Mcp;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>Splitting article markdown into text and image blocks.</summary>
public class ArticleMarkdownTests
{
    private static TextBlock Text(MarkdownBlock b) => Assert.IsType<TextBlock>(b);

    [Fact]
    public void Empty_input_gives_no_blocks()
    {
        Assert.Empty(ArticleMarkdown.Split("").Blocks);
        Assert.Empty(ArticleMarkdown.Split("  \n\n ").Blocks);
    }

    [Fact]
    public void Text_before_the_first_h2_is_a_block_without_heading()
    {
        var split = ArticleMarkdown.Split("Intro line.\n\n## First\n\nBody one.\n");
        Assert.Equal(2, split.Blocks.Count);
        var intro = Text(split.Blocks[0]);
        Assert.Null(intro.Heading);
        Assert.Equal("Intro line.", intro.Body);
        var first = Text(split.Blocks[1]);
        Assert.Equal("First", first.Heading);
        Assert.Equal("Body one.", first.Body);
    }

    [Fact]
    public void Each_h2_starts_a_block_and_the_heading_text_is_trimmed()
    {
        var split = ArticleMarkdown.Split("##   One  \n\nA\n\n## Two\n\nB\n");
        Assert.Equal(["One", "Two"], split.Blocks.Select(b => Text(b).Heading));
        Assert.Equal(["A", "B"], split.Blocks.Select(b => Text(b).Body));
    }

    [Fact]
    public void Heading_without_body_gives_an_empty_body()
    {
        var split = ArticleMarkdown.Split("## Only\n");
        var block = Text(Assert.Single(split.Blocks));
        Assert.Equal("Only", block.Heading);
        Assert.Equal("", block.Body);
    }

    [Fact]
    public void A_paragraph_of_only_an_image_becomes_an_image_block()
    {
        var split = ArticleMarkdown.Split("## T\n\nBefore.\n\n![A cat](https://x.test/c.png)\n\nAfter.\n");
        Assert.Equal(3, split.Blocks.Count);
        Assert.Equal("Before.", Text(split.Blocks[0]).Body);
        var image = Assert.IsType<ImageBlock>(split.Blocks[1]);
        Assert.Equal("https://x.test/c.png", image.Url);
        Assert.Equal("A cat", image.Alt);
        var after = Text(split.Blocks[2]);
        Assert.Null(after.Heading);
        Assert.Equal("After.", after.Body);
    }

    [Fact]
    public void An_inline_image_inside_a_sentence_stays_in_the_text()
    {
        var md = "See ![icon](https://x.test/i.png) here.";
        var block = Text(Assert.Single(ArticleMarkdown.Split(md).Blocks));
        Assert.Equal(md, block.Body);
    }

    [Fact]
    public void Other_heading_levels_stay_in_the_body()
    {
        var md = "# Top\n\ntext\n\n### Deep\n\nmore";
        var block = Text(Assert.Single(ArticleMarkdown.Split(md).Blocks));
        Assert.Null(block.Heading);
        Assert.Equal(md, block.Body);
    }

    [Fact]
    public void Code_fences_are_not_split()
    {
        var md = "```\n## not a heading\n![x](y)\n```";
        var block = Text(Assert.Single(ArticleMarkdown.Split(md).Blocks));
        Assert.Null(block.Heading);
        Assert.Equal(md, block.Body);
    }

    [Fact]
    public void Lists_links_bold_and_italic_come_through_unchanged()
    {
        var body = "- one **bold**\n- two *italic* and [a link](https://x.test)\n\n1. first\n2. second";
        var split = ArticleMarkdown.Split("## H\n\n" + body + "\n");
        Assert.Equal(body, Text(Assert.Single(split.Blocks)).Body);
    }

    [Fact]
    public void Heading_text_drops_inline_markup_markers()
    {
        var split = ArticleMarkdown.Split("## A **bold** `code` title\n\nx");
        Assert.Equal("A bold code title", Text(split.Blocks[0]).Heading);
    }

    [Fact]
    public void Crlf_input_is_split_and_bodies_are_original_slices()
    {
        var body = "Line one\r\nline two\r\n\r\n- a\r\n- b";
        var split = ArticleMarkdown.Split("## H\r\n\r\n" + body + "\r\n\r\n![alt](u.png)\r\n");
        Assert.Equal(2, split.Blocks.Count);
        Assert.Equal(body, Text(split.Blocks[0]).Body);
        Assert.IsType<ImageBlock>(split.Blocks[1]);
    }

    [Fact]
    public void Blocks_round_trip_the_original_markdown()
    {
        var md = "Intro **x**\n\n## A\n\npara\n\n> quote\n\n```\ncode\n```\n\n## B\n\n| a | b |\n|---|---|\n| 1 | 2 |\n";
        var split = ArticleMarkdown.Split(md);
        var rebuilt = string.Join("\n\n", split.Blocks.Select(b =>
        {
            var t = Text(b);
            return t.Heading is null ? t.Body : $"## {t.Heading}\n\n{t.Body}";
        }));
        Assert.Equal(md.TrimEnd(), rebuilt);
    }

    [Fact]
    public void A_reference_definition_at_the_end_of_a_run_stays_intact()
    {
        var split = ArticleMarkdown.Split("Intro\n\n[ref]: http://x\n\n## H\n\nx");
        Assert.Equal("Intro\n\n[ref]: http://x", Text(split.Blocks[0]).Body);
        Assert.Equal("x", Text(split.Blocks[1]).Body);
    }

    [Fact]
    public void A_reference_definition_at_the_end_of_the_input_stays_intact()
    {
        var split = ArticleMarkdown.Split("## H\n\nSee [a][ref].\n\n[ref]: http://x \"Title\"");
        Assert.Equal("See [a][ref].\n\n[ref]: http://x \"Title\"", Text(Assert.Single(split.Blocks)).Body);
    }

    [Theory]
    [InlineData("Intro\n\n[ref]: http://x\n\n## H\n\nx")]
    [InlineData("a  \nhard break\n\n## H\n\nb\\\nbackslash break\n\n![i](u.png)\n\n[r]: http://y\n")]
    [InlineData("## A\r\n\r\n[r]: http://y\r\n\r\n![i](u.png)\r\n\r\n## B\r\n\r\ntext [r]\r\n")]
    [InlineData("## T\n\ntext\n\n- l1\n- l2\n\n![x](a.png)\n![y](b.png)\n")]
    public void Bodies_and_image_markers_equal_the_input_ignoring_whitespace(string md)
    {
        var rebuilt = string.Concat(ArticleMarkdown.Split(md).Blocks.Select(b => b switch
        {
            TextBlock t => (t.Heading is null ? "" : "##" + t.Heading) + t.Body,
            ImageBlock i => $"![{i.Alt}]({i.Url})",
            _ => "",
        }));
        static string Squash(string s) => new(s.Where(c => !char.IsWhiteSpace(c)).ToArray());
        Assert.Equal(Squash(md), Squash(rebuilt));
    }

    [Fact]
    public void A_reference_style_image_stays_text()
    {
        var md = "![a][r]\n\n[r]: http://x/i.png";
        var block = Text(Assert.Single(ArticleMarkdown.Split(md).Blocks));
        Assert.Equal(md, block.Body);
    }

    [Fact]
    public void An_empty_heading_gives_a_null_heading()
    {
        var block = Text(Assert.Single(ArticleMarkdown.Split("##\n\nbody").Blocks));
        Assert.Null(block.Heading);
        Assert.Equal("body", block.Body);
    }

    [Fact]
    public void Adjacent_image_lines_in_one_paragraph_stay_text()
    {
        var md = "![a](1.png)\n![b](2.png)";
        Assert.Equal(md, Text(Assert.Single(ArticleMarkdown.Split(md).Blocks)).Body);
    }

    [Fact]
    public void A_setext_level_two_heading_splits()
    {
        var split = ArticleMarkdown.Split("Title\n-----\n\ntext");
        var block = Text(Assert.Single(split.Blocks));
        Assert.Equal("Title", block.Heading);
        Assert.Equal("text", block.Body);
    }

    [Fact]
    public void A_hidden_marker_hides_the_next_block_only_and_is_left_out_of_the_text()
    {
        var split = ArticleMarkdown.Split(
            "Intro.\n\n<!-- hidden -->\n\n## Secret\n\nHidden body.\n\n## Open\n\nVisible.\n\n<!-- hidden -->\n\n![Alt](https://x.test/a.png)\n\nAfter.");
        Assert.Equal(5, split.Blocks.Count);
        Assert.False(Text(split.Blocks[0]).Hidden);
        Assert.Equal("Intro.", Text(split.Blocks[0]).Body);
        Assert.True(Text(split.Blocks[1]).Hidden);
        Assert.Equal("Secret", Text(split.Blocks[1]).Heading);
        Assert.Equal("Hidden body.", Text(split.Blocks[1]).Body);
        Assert.False(Text(split.Blocks[2]).Hidden);
        Assert.Equal("Visible.", Text(split.Blocks[2]).Body);
        Assert.True(Assert.IsType<ImageBlock>(split.Blocks[3]).Hidden);
        Assert.False(Text(split.Blocks[4]).Hidden);
        Assert.DoesNotContain(split.Blocks.OfType<TextBlock>(), b => b.Body.Contains("hidden"));
    }

    [Fact]
    public void A_hidden_marker_before_text_without_heading_hides_that_text()
    {
        var split = ArticleMarkdown.Split("Open.\n\n<!-- hidden -->\nSecret line.\n");
        Assert.Equal(2, split.Blocks.Count);
        Assert.False(Text(split.Blocks[0]).Hidden);
        var hidden = Text(split.Blocks[1]);
        Assert.True(hidden.Hidden);
        Assert.Equal("Secret line.", hidden.Body);
    }

    [Fact]
    public void Other_comments_and_a_marker_inside_a_paragraph_stay_text()
    {
        var split = ArticleMarkdown.Split("<!-- note -->\n\nText <!-- hidden --> inline.");
        var block = Text(Assert.Single(split.Blocks));
        Assert.False(block.Hidden);
        Assert.Contains("<!-- note -->", block.Body);
        Assert.Contains("<!-- hidden --> inline.", block.Body);
    }

    [Fact]
    public void A_trailing_marker_hides_nothing()
    {
        var block = Text(Assert.Single(ArticleMarkdown.Split("Text.\n\n<!-- hidden -->\n").Blocks));
        Assert.False(block.Hidden);
        Assert.Equal("Text.", block.Body);
    }

    [Fact]
    public void An_image_title_is_dropped()
    {
        var image = Assert.IsType<ImageBlock>(Assert.Single(ArticleMarkdown.Split("![a](u.png \"t\")").Blocks));
        Assert.Equal("u.png", image.Url);
    }
}
