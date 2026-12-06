using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace ParksComputing.Engine.Pages.Services;

/// <summary>One question of a page of questions, and its answer in plain
/// words.</summary>
public sealed record FaqItem(string Question, string Answer);

/// <summary>
/// A page of questions and answers as data. A Markdown page with
/// <c>faq: true</c> in its front matter is read as one: each second-level
/// heading is a question, and the paragraphs and lists under it, down to the
/// next second-level heading, are its answer. The layout gives the result to
/// search engines and AI readers as schema.org's FAQPage, so the data always
/// says what the page says and nobody keeps a second copy in step.
/// </summary>
public static class FaqData {
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseEmphasisExtras()
        .UseAutoLinks()
        .UseGenericAttributes()
        .Build();

    /// <summary>A line that is only a shortcode, such as a form, is not part
    /// of an answer.</summary>
    private static readonly Regex ShortcodeOnly = new(@"^\{\{[^}]*\}\}$", RegexOptions.Compiled);

    /// <summary>The questions a Markdown body asks and answers, in order. A
    /// heading with nothing to read under it is left out, since a question
    /// without an answer is no use as data.</summary>
    public static IReadOnlyList<FaqItem> From(string markdown) {
        var doc = Markdown.Parse(markdown ?? "", Pipeline);
        var items = new List<FaqItem>();
        string? question = null;
        var answer = new List<string>();
        void Close() {
            if (question is { Length: > 0 } && answer.Count > 0) { items.Add(new FaqItem(question, string.Join(" ", answer))); }
            answer.Clear();
        }
        foreach (var block in doc) {
            if (block is HeadingBlock { Level: 2 } heading) {
                Close();
                question = Squeeze(TextOf(heading.Inline));
                continue;
            }
            if (question is null) { continue; }
            Collect(block, answer);
        }
        Close();
        return items;
    }

    /* An answer is what a person reads under the question: paragraphs, list
       items, quotations and smaller headings. A block of raw HTML is left
       out, since on a page it is usually a panel or a button and not part
       of the answer, and so is code. */
    private static void Collect(Block block, List<string> parts) {
        switch (block) {
            case HtmlBlock:
            case CodeBlock:
                return;
            case LeafBlock leaf when leaf.Inline is not null:
                var text = Squeeze(TextOf(leaf.Inline));
                if (text.Length > 0 && !ShortcodeOnly.IsMatch(text)) { parts.Add(text); }
                return;
            case ContainerBlock container:
                foreach (var child in container) { Collect(child, parts); }
                return;
        }
    }

    private static string TextOf(ContainerInline? inline) {
        var sb = new StringBuilder();
        Append(inline, sb);
        return sb.ToString();
    }

    private static void Append(Inline? inline, StringBuilder sb) {
        switch (inline) {
            case null: return;
            case LiteralInline literal: sb.Append(literal.Content.ToString()); return;
            case CodeInline code: sb.Append(code.Content); return;
            case LineBreakInline: sb.Append(' '); return;
            case HtmlEntityInline entity: sb.Append(entity.Transcoded.ToString()); return;
            case HtmlInline: return;
            // A picture says nothing in plain words; a link says its own text.
            case LinkInline { IsImage: true }: return;
            case ContainerInline container:
                foreach (var child in container) { Append(child, sb); }
                return;
        }
    }

    private static string Squeeze(string s) => Regex.Replace(s, @"\s+", " ").Trim();
}
