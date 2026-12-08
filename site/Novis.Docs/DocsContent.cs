using System.Collections.Frozen;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Novis.Docs;

/// <summary>A chapter of the docs: its address (<c>docs/{Slug}</c>), title, and Markdown file in Content/.</summary>
internal sealed record DocPage(int Number, string Slug, string Title, string Summary)
{
    public string Href => $"docs/{Slug}";

    public string Label => Number.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>A heading on a page, for the page's outline and for search results.</summary>
internal sealed record DocHeading(string Id, string Text);

/// <summary>A searchable part of a page: the text from one heading to the next.</summary>
internal sealed record DocSection(string Title, string Href, string PageTitle, string Text);

/// <summary>A chapter rendered: its HTML and its outline.</summary>
internal sealed record RenderedPage(string Html, IReadOnlyList<DocHeading> Outline);

/// <summary>The chapters, in reading order, rendered from the Markdown embedded in this assembly.</summary>
internal static partial class DocsContent
{
    public const string Repository = "https://github.com/joadan/Novis";

    public static IReadOnlyList<DocPage> Pages { get; } =
    [
        new(1, "getting-started", "Getting started", "Add Novis to an app, write a job, and see it run."),
        new(2, "jobs", "Jobs", "Job classes, their attributes, progress, logging, retries and timeouts."),
        new(3, "schedules", "Schedules", "Cron with seconds, time zones, misfires, and changing a schedule."),
        new(4, "storage", "Storage", "The in-memory store and the EF Core stores for SQL Server, PostgreSQL and SQLite."),
        new(5, "hosting", "Hosting", "Roles, running workers apart from the dashboard, options, and telemetry."),
        new(6, "dashboard", "Dashboard", "The Blazor Server and WebAssembly dashboards, embedding one in your Blazor app, and who may see them."),
        new(7, "http-api", "HTTP API", "Endpoints, live events, and the typed .NET client."),
    ];

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .Build();

    private static readonly Lazy<FrozenDictionary<string, RenderedPage>> Rendered = new(static () =>
        Pages.ToFrozenDictionary(static p => p.Slug, static p => RenderPage(Read(p.Slug)), StringComparer.Ordinal));

    private static readonly Lazy<IReadOnlyList<DocSection>> Sections = new(BuildSections);

    public static DocPage? Find(string slug) => Pages.FirstOrDefault(p => p.Slug == slug);

    public static RenderedPage Render(DocPage page) => Rendered.Value[page.Slug];

    /// <summary>Renders a Markdown snippet, such as the code on the home page.</summary>
    public static string RenderSnippet(string markdown) => RenderPage(markdown).Html;

    public static string SourceUrl(DocPage page) => $"{Repository}/blob/master/site/Novis.Docs/Content/{page.Slug}.md";

    /// <summary>
    /// Sections whose title or text contain every word of <paramref name="query"/>, best first: a
    /// match in a heading counts more than one in the text.
    /// </summary>
    public static IReadOnlyList<(DocSection Section, string Snippet)> Search(string query, int limit = 8)
    {
        string[] terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0)
        {
            return [];
        }

        return Sections.Value
            .Select(s => (Section: s, Score: Score(s, terms)))
            .Where(r => r.Score > 0)
            .OrderByDescending(r => r.Score)
            .Take(limit)
            .Select(r => (r.Section, Snippet(r.Section.Text, terms[0])))
            .ToList();
    }

    private static int Score(DocSection section, string[] terms)
    {
        int score = 0;
        foreach (string term in terms)
        {
            bool inTitle = section.Title.Contains(term, StringComparison.OrdinalIgnoreCase);
            bool inPage = section.PageTitle.Contains(term, StringComparison.OrdinalIgnoreCase);
            bool inText = section.Text.Contains(term, StringComparison.OrdinalIgnoreCase);
            if (!inTitle && !inPage && !inText)
            {
                return 0;
            }

            score += (inTitle ? 10 : 0) + (inPage ? 3 : 0) + Math.Min(Occurrences(section.Text, term), 5);
        }

        return score;
    }

    private static int Occurrences(string text, string term)
    {
        int count = 0;
        for (int at = text.IndexOf(term, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(term, at + term.Length, StringComparison.OrdinalIgnoreCase))
        {
            count++;
        }

        return count;
    }

    private static string Snippet(string text, string term)
    {
        int at = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        if (at < 0)
        {
            return text.Length <= 120 ? text : text[..120].TrimEnd() + "…";
        }

        // About 50 characters before the match and 70 after, widened to whole words.
        int start = Math.Max(0, at - 50);
        int end = Math.Min(text.Length, at + term.Length + 70);
        while (start > 0 && !char.IsWhiteSpace(text[start - 1]))
        {
            start--;
        }

        while (end < text.Length && !char.IsWhiteSpace(text[end]))
        {
            end++;
        }
        return (start > 0 ? "…" : "") + text[start..end].Trim() + (end < text.Length ? "…" : "");
    }

    private static RenderedPage RenderPage(string markdown)
    {
        MarkdownDocument document = Markdown.Parse(markdown, Pipeline);

        using StringWriter writer = new();
        HtmlRenderer renderer = new(writer);
        Pipeline.Setup(renderer);
        renderer.ObjectRenderers.Replace<Markdig.Renderers.Html.CodeBlockRenderer>(new HighlightingCodeBlockRenderer());
        renderer.Render(document);
        writer.Flush();

        List<DocHeading> outline = [.. document.Descendants<HeadingBlock>()
            .Where(static h => h.Level == 2 && h.GetAttributes().Id is not null)
            .Select(static h => new DocHeading(h.GetAttributes().Id!, InlineText(h.Inline)))];

        return new RenderedPage(writer.ToString(), outline);
    }

    private static List<DocSection> BuildSections()
    {
        List<DocSection> sections = [];
        foreach (DocPage page in Pages)
        {
            string markdown = Read(page.Slug);
            MarkdownDocument document = Markdown.Parse(markdown, Pipeline);

            string title = page.Title;
            string href = page.Href;
            StringBuilder text = new();
            foreach (Block block in document)
            {
                if (block is HeadingBlock { Level: 2 } heading && heading.GetAttributes().Id is { } id)
                {
                    Add();
                    title = InlineText(heading.Inline);
                    href = $"{page.Href}#{id}";
                    continue;
                }

                string source = markdown.Substring(block.Span.Start, Math.Min(block.Span.Length, markdown.Length - block.Span.Start));
                text.Append(' ').Append(Markdown.ToPlainText(source, Pipeline));
            }

            Add();

            void Add()
            {
                string plain = Whitespace().Replace(text.ToString(), " ").Trim();
                if (plain.Length > 0 || title != page.Title)
                {
                    sections.Add(new DocSection(title, href, page.Title, plain));
                }

                text.Clear();
            }
        }

        sections.Add(new DocSection("Cron playground", "cron", "Try it",
            "Type a cron expression with seconds and a time zone, and see the next occurrences, computed with Cronos as the scheduler does."));
        sections.Add(new DocSection("Live demo", "demo/", "Try it",
            "The dashboard and the whole Novis engine, scheduler, worker and in-memory store, running in your browser with sample jobs."));
        return sections;
    }

    private static string InlineText(ContainerInline? inline)
    {
        StringBuilder text = new();
        Append(inline);
        return text.ToString();

        void Append(Inline? node)
        {
            switch (node)
            {
                case LiteralInline literal:
                    text.Append(literal.Content.ToString());
                    break;
                case CodeInline code:
                    text.Append(code.Content);
                    break;
                case ContainerInline container:
                    foreach (Inline child in container)
                    {
                        Append(child);
                    }

                    break;
            }
        }
    }

    private static string Read(string slug)
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"docs/{slug}.md")
            ?? throw new InvalidOperationException($"The docs page {slug} is missing.");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}

/// <summary>Writes fenced code as a labelled block with a copy button, its code highlighted by <see cref="CodeHighlighter"/>.</summary>
internal sealed class HighlightingCodeBlockRenderer : HtmlObjectRenderer<CodeBlock>
{
    protected override void Write(HtmlRenderer renderer, CodeBlock block)
    {
        string language = (block as FencedCodeBlock)?.Info?.Trim().ToLowerInvariant() ?? "";
        string code = block.Lines.ToString();
        string label = language switch
        {
            "csharp" or "cs" => "C#",
            "json" => "JSON",
            "powershell" or "pwsh" => "PowerShell",
            "bash" or "sh" => "Shell",
            _ => "",
        };

        renderer.Write("<div class=\"code\">");
        renderer.Write("<div class=\"code-head\"><span class=\"code-lang\">").Write(label).Write("</span>");
        renderer.Write("<button type=\"button\" class=\"copy\" aria-label=\"Copy code\">Copy</button></div>");
        renderer.Write("<pre><code>").Write(CodeHighlighter.Highlight(code, language)).Write("</code></pre></div>");
    }
}
