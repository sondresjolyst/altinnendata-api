using System.Text;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace altinnendata_api.Features.Mcp
{
    /// <summary>One block of an article body. Either a <see cref="TextBlock"/> or an <see cref="ImageBlock"/>.</summary>
    public abstract record MarkdownBlock;

    /// <summary>
    /// A text block. <c>Body</c> is the original markdown. <c>Heading</c> is the plain text of a leading <c>##</c> heading.
    /// <c>Hidden</c> is set when a <c>&lt;!-- hidden --&gt;</c> line came right before it.
    /// </summary>
    public sealed record TextBlock(string? Heading, string Body, bool Hidden = false) : MarkdownBlock;

    /// <summary>An image that stood alone in its paragraph. <c>Hidden</c> as on <see cref="TextBlock"/>.</summary>
    public sealed record ImageBlock(string Url, string Alt, bool Hidden = false) : MarkdownBlock;

    public sealed record MarkdownSplit(IReadOnlyList<MarkdownBlock> Blocks);

    /// <summary>
    /// Splits markdown into article blocks. It only splits and does not check lengths. The limits live in
    /// <see cref="altinnendata_api.Features.Articles.ArticleSections"/> (MaxHeading, MaxBody, MaxAlt).
    /// Level 2 headings split, both <c>##</c> and setext (underlined with dashes). An empty heading gives a null Heading.
    /// A paragraph becomes an image block only when it is a single inline <c>![alt](url)</c>.
    /// Reference-style images and paragraphs with several image lines stay text. Image titles are dropped.
    /// Heading text keeps literals, code and autolink addresses, and drops inline HTML tags.
    /// Text bodies are slices of the input from one split point to the next, trimmed at the end.
    /// A top-level line that is exactly <see cref="HiddenMarker"/> is a split point. It is left out of the text and
    /// marks the next block as hidden.
    /// </summary>
    public static class ArticleMarkdown
    {
        private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
            .UsePreciseSourceLocation()
            .Build();

        /// <summary>The line before a block that is hidden on the site.</summary>
        public const string HiddenMarker = "<!-- hidden -->";

        public static MarkdownSplit Split(string markdown)
        {
            markdown ??= "";
            var document = Markdig.Markdown.Parse(markdown, Pipeline);
            var blocks = new List<MarkdownBlock>();

            string? heading = null;
            var hasHeading = false;
            var bodyStart = -1;
            var pendingHidden = false;
            var textHidden = false;

            void Flush(int end)
            {
                if (hasHeading || bodyStart >= 0)
                {
                    var body = bodyStart >= 0 && end > bodyStart ? markdown[bodyStart..end].TrimEnd() : "";
                    blocks.Add(new TextBlock(heading, body, textHidden));
                }
                heading = null;
                hasHeading = false;
                bodyStart = -1;
                textHidden = false;
            }

            // The marker applies to the block that starts next.
            bool TakeHidden()
            {
                var hidden = pendingHidden;
                pendingHidden = false;
                return hidden;
            }

            foreach (var block in InSourceOrder(document))
            {
                if (block is HtmlBlock html && IsHiddenMarker(markdown, html))
                {
                    Flush(html.Span.Start);
                    pendingHidden = true;
                }
                else if (block is HeadingBlock { Level: 2 } h)
                {
                    Flush(h.Span.Start);
                    textHidden = TakeHidden();
                    var text = h.Inline is null ? "" : PlainText(h.Inline).Trim();
                    heading = text.Length == 0 ? null : text;
                    hasHeading = true;
                }
                else if (block is ParagraphBlock p && StandaloneImage(p) is { } image)
                {
                    Flush(p.Span.Start);
                    blocks.Add(image with { Hidden = TakeHidden() });
                }
                else
                {
                    if (bodyStart < 0)
                    {
                        bodyStart = block.Span.Start;
                        if (!hasHeading) textHidden = TakeHidden();
                    }
                }
            }
            Flush(markdown.Length);

            return new MarkdownSplit(blocks);
        }

        private static bool IsHiddenMarker(string markdown, HtmlBlock html) =>
            html.Span.Start >= 0 && html.Span.End < markdown.Length
            && markdown.AsSpan(html.Span.Start, html.Span.Length).Trim().SequenceEqual(HiddenMarker);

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
