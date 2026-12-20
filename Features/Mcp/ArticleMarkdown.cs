using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace altinnendata_api.Features.Mcp
{
    /// <summary>One block of an article body: a <see cref="TextBlock"/>, an <see cref="ImageBlock"/> or a <see cref="HiddenPlaceholder"/>.</summary>
    public abstract record MarkdownBlock;

    /// <summary>A text block. <c>Body</c> is the original markdown. <c>Heading</c> is the plain text of a leading <c>##</c> heading.</summary>
    public sealed record TextBlock(string? Heading, string Body) : MarkdownBlock;

    /// <summary>An image that stood alone in its paragraph.</summary>
    public sealed record ImageBlock(string Url, string Alt) : MarkdownBlock;

    /// <summary>A <c>&lt;!-- hidden block N --&gt;</c> line: the hidden block at index N of the stored sections goes here.</summary>
    public sealed record HiddenPlaceholder(int Index) : MarkdownBlock;

    public sealed record MarkdownSplit(IReadOnlyList<MarkdownBlock> Blocks);

    /// <summary>
    /// Splits markdown into article blocks. It only splits and does not check lengths. The limits live in
    /// <see cref="altinnendata_api.Features.Articles.ArticleSections"/> (MaxHeading, MaxBody, MaxAlt).
    /// Level 2 headings split, both <c>##</c> and setext (underlined with dashes). An empty heading gives a null Heading.
    /// A paragraph becomes an image block only when it is a single inline <c>![alt](url)</c>.
    /// Reference-style images and paragraphs with several image lines stay text. Image titles are dropped.
    /// Heading text keeps literals, code and autolink addresses, and drops inline HTML tags.
    /// Text bodies are slices of the input from one split point to the next, trimmed at the end.
    /// Two top-level comment lines are split points and are left out of the text: <see cref="BlockSeparator"/>, which
    /// only ends the block before it, and <c>&lt;!-- hidden block N --&gt;</c>, which becomes a <see cref="HiddenPlaceholder"/>.
    /// </summary>
    public static partial class ArticleMarkdown
    {
        private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
            .UsePreciseSourceLocation()
            .Build();

        /// <summary>The line between two blocks that markdown alone would join, such as two text blocks without a heading.</summary>
        public const string BlockSeparator = "<!-- block -->";

        /// <summary>The line that stands for hidden block <paramref name="index"/>.</summary>
        public static string HiddenLine(int index) => $"<!-- hidden block {index} -->";

        [GeneratedRegex(@"^<!-- hidden block (\d{1,4}) -->$")]
        private static partial Regex HiddenPattern();

        public static MarkdownSplit Split(string markdown)
        {
            markdown ??= "";
            var document = Markdig.Markdown.Parse(markdown, Pipeline);
            var blocks = new List<MarkdownBlock>();

            string? heading = null;
            var hasHeading = false;
            var bodyStart = -1;

            void Flush(int end)
            {
                if (hasHeading || bodyStart >= 0)
                {
                    var body = bodyStart >= 0 && end > bodyStart ? markdown[bodyStart..end].TrimEnd() : "";
                    blocks.Add(new TextBlock(heading, body));
                }
                heading = null;
                hasHeading = false;
                bodyStart = -1;
            }

            foreach (var block in InSourceOrder(document))
            {
                var comment = block is HtmlBlock html ? Line(markdown, html) : null;
                if (comment == BlockSeparator)
                {
                    Flush(block.Span.Start);
                }
                else if (comment != null && HiddenPattern().Match(comment) is { Success: true } hidden)
                {
                    Flush(block.Span.Start);
                    blocks.Add(new HiddenPlaceholder(int.Parse(hidden.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)));
                }
                else if (block is HeadingBlock { Level: 2 } h)
                {
                    Flush(h.Span.Start);
                    var text = h.Inline is null ? "" : PlainText(h.Inline).Trim();
                    heading = text.Length == 0 ? null : text;
                    hasHeading = true;
                }
                else if (block is ParagraphBlock p && StandaloneImage(p) is { } image)
                {
                    Flush(p.Span.Start);
                    blocks.Add(image);
                }
                else
                {
                    if (bodyStart < 0) bodyStart = block.Span.Start;
                }
            }
            Flush(markdown.Length);

            return new MarkdownSplit(blocks);
        }

        /// <summary>The trimmed source of an HTML block.</summary>
        private static string? Line(string markdown, HtmlBlock html) =>
            html.Span.Start >= 0 && html.Span.End < markdown.Length
                ? markdown.Substring(html.Span.Start, html.Span.Length).Trim()
                : null;

        /// <summary>
        /// Markdig moves link reference definitions into a group at the end of the document.
        /// This puts each definition back at its place in the source.
        /// </summary>
        private static IEnumerable<Block> InSourceOrder(MarkdownDocument document) =>
            document
                .SelectMany(b => b is LinkReferenceDefinitionGroup group ? group.Cast<Block>().Where(d => d.Span.Length > 0) : [b])
                .OrderBy(b => b.Span.Start);

        private static string PlainText(ContainerInline container)
        {
            var text = new StringBuilder();
            foreach (var inline in container)
            {
                switch (inline)
                {
                    case LiteralInline literal:
                        text.Append(literal.Content.ToString());
                        break;
                    case CodeInline code:
                        text.Append(code.Content);
                        break;
                    case AutolinkInline auto:
                        text.Append(auto.Url);
                        break;
                    case LineBreakInline:
                        text.Append(' ');
                        break;
                    case ContainerInline nested:
                        text.Append(PlainText(nested));
                        break;
                }
            }
            return text.ToString();
        }

        private static ImageBlock? StandaloneImage(ParagraphBlock paragraph)
        {
            if (paragraph.Inline is null) return null;
            var parts = paragraph.Inline.Where(i => i is not LineBreakInline).ToList();
            if (parts.Count != 1 || parts[0] is not LinkInline { IsImage: true, Label: null } link) return null;
            if (string.IsNullOrWhiteSpace(link.Url)) return null;
            return new ImageBlock(link.Url, PlainText(link).Trim());
        }
    }
}
