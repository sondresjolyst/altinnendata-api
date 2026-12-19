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
}
