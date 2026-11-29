using System.Collections.Frozen;
using System.Reflection;

using Markdig;

namespace Novis.Docs;

/// <summary>A page of the docs: its address (<c>docs/{Slug}</c>), its title, and its Markdown file in Content/.</summary>
internal sealed record DocPage(string Slug, string Title, string Summary);

/// <summary>The docs pages, in reading order, rendered from the Markdown embedded in this assembly.</summary>
internal static class DocsContent
{
    public const string Repository = "https://github.com/joadan/Novis";

    public static IReadOnlyList<DocPage> Pages { get; } =
    [
        new("getting-started", "Getting started", "Add Novis to an app, write a job, and see it run."),
        new("jobs", "Jobs", "Job classes, their attributes, progress, logging, retries and timeouts."),
        new("schedules", "Schedules", "Cron with seconds, time zones, misfires, and changing a schedule."),
        new("storage", "Storage", "The in-memory store and the EF Core stores for SQL Server, PostgreSQL and SQLite."),
        new("hosting", "Hosting", "Roles, running workers apart from the dashboard, options, and telemetry."),
        new("dashboard", "Dashboard", "The Blazor Server and WebAssembly dashboards, and who may see them."),
        new("http-api", "HTTP API", "Endpoints, live events, and the typed .NET client."),
    ];

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .Build();

    private static readonly FrozenDictionary<string, string> Html = Pages.ToFrozenDictionary(
        static p => p.Slug,
        static p => Render(Read($"docs/{p.Slug}.md")),
        StringComparer.Ordinal);

    public static DocPage? Find(string slug) => Pages.FirstOrDefault(p => p.Slug == slug);

    public static string HtmlOf(DocPage page) => Html[page.Slug];

    /// <summary>Renders a Markdown snippet, such as the code on the home page.</summary>
    public static string Render(string markdown) => Markdown.ToHtml(markdown, Pipeline);

    public static string SourceUrl(DocPage page) => $"{Repository}/blob/master/site/Novis.Docs/Content/{page.Slug}.md";

    private static string Read(string name)
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The docs page {name} is missing.");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
