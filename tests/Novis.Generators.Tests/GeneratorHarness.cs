using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Novis.Generators.Tests;

/// <summary>Compiles source against Novis, runs the generator, and returns what it produced.</summary>
internal static class GeneratorHarness
{
    private static readonly ImmutableArray<MetadataReference> References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(p => p.Length > 0)
            .Select(p => MetadataReference.CreateFromFile(p)),
    ];

    public static GeneratorResult Run(params string[] sources)
    {
        var compilation = CSharpCompilation.Create(
            "TestJobs",
            sources.Select((s, i) => CSharpSyntaxTree.ParseText(s, path: $"Jobs{i}.cs")),
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new JobGenerator())
            .RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out ImmutableArray<Diagnostic> diagnostics);

        GeneratorRunResult run = driver.GetRunResult().Results.Single();
        return new GeneratorResult(
            sources,
            run.GeneratedSources.SingleOrDefault().SourceText?.ToString(),
            diagnostics,
            [.. updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)]);
    }
}

/// <param name="Inputs">The sources compiled, in file order.</param>
/// <param name="Source">The generated AddJobs() source, or null when nothing was generated.</param>
/// <param name="Diagnostics">What the generator reported.</param>
/// <param name="CompileErrors">Compiler errors in the source plus the generated code.</param>
internal sealed record GeneratorResult(string[] Inputs, string? Source, ImmutableArray<Diagnostic> Diagnostics, ImmutableArray<Diagnostic> CompileErrors)
{
    public IEnumerable<string> Ids => Diagnostics.Select(d => d.Id);

    /// <summary>The source text a diagnostic points at.</summary>
    public string TextAt(Diagnostic diagnostic)
    {
        string path = diagnostic.Location.GetLineSpan().Path;
        string input = Inputs[int.Parse(path["Jobs".Length..^".cs".Length], System.Globalization.CultureInfo.InvariantCulture)];
        return input.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
    }
}
