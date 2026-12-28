namespace AI.Web.Markdown;

using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

/// <summary>
/// Renders message markdown to the HTML the transcript injects into the DOM.
/// </summary>
/// <remarks>
/// <c>DisableHtml</c> escapes raw HTML in the source, so <c>&lt;script&gt;</c> written in a message
/// arrives as text. It does not cover what Markdig emits from markdown syntax itself: a
/// <c>javascript:</c> or <c>data:</c> link target, or the attributes the advanced extensions let
/// markdown attach to an element (<c>{onclick=…}</c>). An HTML sanitizer used to strip those and
/// was removed deliberately — it cost about 45% of the rendering time of a long transcript.
/// </remarks>
public sealed class SafeMarkdownRenderer : IMarkdownRenderer
{
    private readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .DisableHtml()
        .Build();

    private readonly MarkdownPipeline _user = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .UseSoftlineBreakAsHardlineBreak()
        .DisableHtml()
        .Build();

    /// <summary>
    /// No advanced extensions here: the attribute syntax they add is what lets markdown hang an
    /// event handler on an element, and a label written by a model is not worth that surface.
    /// </summary>
    private readonly MarkdownPipeline _inline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .Build();

    public string Render(string markdown) => RenderLinks(markdown, _pipeline);

    public (int Consumed, string Completed, string Tail) RenderStreaming(string markdown)
    {
        var document = Markdown.Parse(markdown, _pipeline);
        // Leave the last top-level block open. A blank line inside a list, quote or fence
        // does not start a new top-level block. References and attributes can affect other
        // blocks, so keep their context together until the final full render.
        if (document.Count > 1 && document[^1].Column == 0)
        {
            var start = document[^1].Span.Start;
            var prefix = markdown.AsSpan(0, start);
            if ((prefix.EndsWith("\n\n") || prefix.EndsWith("\r\n\r\n")) &&
                !HasSharedContext(document, prefix))
            {
                var full = RenderLinks(document, _pipeline);
                var tail = Render(markdown[start..]);
                if (tail.Length > 0 && full.EndsWith(tail, StringComparison.Ordinal))
                    return (start, full[..^tail.Length], tail);
                return (0, string.Empty, full);
            }
        }
        return (0, string.Empty, RenderLinks(document, _pipeline));
    }

    private static bool HasSharedContext(MarkdownDocument document, ReadOnlySpan<char> prefix)
    {
        // Brackets and braces inside a fenced code block are literal. Keep checking the
        // gaps between blocks too, as reference definitions can disappear from the AST.
        var offset = 0;
        for (var i = 0; i < document.Count - 1; i++)
        {
            if (document[i] is not FencedCodeBlock fence || fence.Span.Start < offset ||
                fence.Span.End >= prefix.Length) continue;
            if (prefix[offset..fence.Span.Start].IndexOfAny('[', '{') >= 0) return true;
            offset = fence.Span.End + 1;
        }
        return prefix[offset..].IndexOfAny('[', '{') >= 0;
    }

    public string RenderUser(string markdown) => RenderLinks(markdown, _user);

    private static string RenderLinks(string markdown, MarkdownPipeline pipeline)
    {
        return RenderLinks(Markdown.Parse(markdown, pipeline), pipeline);
    }

    private static string RenderLinks(MarkdownDocument document, MarkdownPipeline pipeline)
    {
        foreach (var link in document.Descendants<LinkInline>())
        {
            if (link.IsImage || link.Url is not { } url) continue;
            var target = url.Split('?', 2)[0];
            var kind = target switch
            {
                "aiclient://navigate/settings.skills" => "mention-skill",
                "aiclient://navigate/settings.tools" => "mention-tool",
                _ => null
            };
            if (kind is null) continue;
            link.GetAttributes().AddClass("mention-link");
            link.GetAttributes().AddClass(kind);
        }
        return Markdown.ToHtml(document, pipeline);
    }

    public string RenderInline(string markdown)
    {
        // Folding the source onto one line is what makes this inline: a list or a fence needs its
        // own lines to be one, so without them the syntax stays the literal text it looks like.
        var single = string.Join(' ', (markdown ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var html = RenderLinks(single, _inline).Trim();
        return html.StartsWith("<p>", StringComparison.Ordinal) && html.EndsWith("</p>", StringComparison.Ordinal)
            ? html[3..^4]
            : html;
    }
}
