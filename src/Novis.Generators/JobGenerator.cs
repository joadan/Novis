using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;

using Cronos;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Novis.Generators;

/// <summary>
/// Finds the classes marked with <c>[RecurringJob]</c> or <c>[Job]</c> in the compilation, reports
/// mistakes in them as compile errors, and generates an internal <c>AddJobs()</c> extension on
/// <c>NovisBuilder</c> that registers the valid ones.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class JobGenerator : IIncrementalGenerator
{
    internal const string JobAttributeName = "Novis.JobAttribute";
    internal const string RecurringJobAttributeName = "Novis.RecurringJobAttribute";
    private const string JobInterfaceName = "Novis.IJob";

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValueProvider<ImmutableArray<JobCandidate>> recurring = context.SyntaxProvider
            .ForAttributeWithMetadataName(RecurringJobAttributeName, IsClass, static (c, ct) => Read(c, recurring: true, ct))
            .Collect();
        IncrementalValueProvider<ImmutableArray<JobCandidate>> triggered = context.SyntaxProvider
            .ForAttributeWithMetadataName(JobAttributeName, IsClass, static (c, ct) => Read(c, recurring: false, ct))
            .Collect();
        IncrementalValueProvider<string> assemblyName = context.CompilationProvider
            .Select(static (c, _) => c.AssemblyName ?? "this assembly");

        context.RegisterSourceOutput(recurring.Combine(triggered).Combine(assemblyName), static (spc, input) =>
        {
            ((ImmutableArray<JobCandidate> scheduled, ImmutableArray<JobCandidate> manual), string assembly) = input;
            Emit(spc, scheduled.AddRange(manual), assembly);
        });
    }

    private static bool IsClass(SyntaxNode node, CancellationToken _) => node is ClassDeclarationSyntax;

    private static JobCandidate Read(GeneratorAttributeSyntaxContext context, bool recurring, CancellationToken cancellationToken)
    {
        var type = (INamedTypeSymbol)context.TargetSymbol;
        AttributeData attribute = context.Attributes[0];
        var syntax = attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) as AttributeSyntax;

        string? name = null;
        int maxAttempts = 1;
        int timeoutSeconds = 0;
        foreach (KeyValuePair<string, TypedConstant> argument in attribute.NamedArguments)
        {
            switch (argument.Key)
            {
                case "Name":
                    name = argument.Value.Value as string;
                    break;
                case "MaxAttempts" when argument.Value.Value is int value:
                    maxAttempts = value;
                    break;
                case "TimeoutSeconds" when argument.Value.Value is int value:
                    timeoutSeconds = value;
                    break;
            }
        }

        string? cron = null;
        string? cronError = null;
        if (recurring)
        {
            cron = attribute.ConstructorArguments.Length == 1 ? attribute.ConstructorArguments[0].Value as string : null;
            cronError = CheckCron(cron);
        }

        INamedTypeSymbol? jobInterface = context.SemanticModel.Compilation.GetTypeByMetadataName(JobInterfaceName);
        bool implementsJob = jobInterface is not null
            && type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, jobInterface));

        return new JobCandidate(
            TypeName: type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            DisplayName: type.ToDisplayString(),
            JobName: name ?? type.Name,
            NameIsSet: name is not null,
            Recurring: recurring,
            Cron: cron,
            CronError: cronError,
            MaxAttempts: maxAttempts,
            TimeoutSeconds: timeoutSeconds,
            ImplementsJob: implementsJob,
            Kind: type.IsAbstract ? "abstract" : IsGeneric(type) ? "generic" : null,
            Accessible: IsAccessible(type),
            HasPublicConstructor: type.InstanceConstructors.Any(c => c.DeclaredAccessibility == Accessibility.Public),
            Attribute: LocationInfo.From(syntax?.GetLocation() ?? type.Locations.FirstOrDefault()),
            CronArgument: LocationInfo.Optional(syntax?.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals is null)?.GetLocation()),
            NameArgument: LocationInfo.Optional(NamedArgument(syntax, "Name")),
            MaxAttemptsArgument: LocationInfo.Optional(NamedArgument(syntax, "MaxAttempts")),
            TimeoutArgument: LocationInfo.Optional(NamedArgument(syntax, "TimeoutSeconds")));
    }

    /// <summary>Parses the expression as the scheduler does; returns why it's invalid, or null.</summary>
    internal static string? CheckCron(string? cron)
    {
        if (cron is null || cron.Trim().Length == 0)
        {
            return "it is empty";
        }

        // Five fields is the classic crontab format; Cronos's own message for it doesn't say so.
        int fields = cron.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
        if (!cron.TrimStart().StartsWith("@", StringComparison.Ordinal) && fields != 6)
        {
            return $"it has {fields} fields, but Novis cron expressions have 6, starting with seconds (for example \"0 */5 * * * *\" for every five minutes)";
        }

        try
        {
            CronExpression.Parse(cron, CronFormat.IncludeSeconds);
            return null;
        }
        catch (CronFormatException ex)
        {
            return ex.Message;
        }
    }

    private static Location? NamedArgument(AttributeSyntax? syntax, string name) =>
        syntax?.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals?.Name.Identifier.Text == name)?.GetLocation();

    private static bool IsGeneric(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? t = type; t is not null; t = t.ContainingType)
        {
            if (t.TypeParameters.Length > 0)
            {
                return true;
            }
        }

        return false;
    }

    // The generated class is internal and top-level, so the job and every type containing it must be
    // visible across the assembly.
    private static bool IsAccessible(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? t = type; t is not null; t = t.ContainingType)
        {
            if (t.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
            {
                return false;
            }
        }

        return true;
    }

    private static void Emit(SourceProductionContext context, ImmutableArray<JobCandidate> candidates, string assemblyName)
    {
        if (candidates.IsEmpty)
        {
            return;
        }

        // Sorted, so diagnostics and the generated code don't depend on the order files are read in.
        JobCandidate[] sorted = [.. candidates.OrderBy(c => c.Attribute.FilePath, StringComparer.Ordinal).ThenBy(c => c.Attribute.Span.Start)];
        var markedTwice = new HashSet<string>(sorted.Where(c => !c.Recurring).Select(c => c.TypeName)
            .Intersect(sorted.Where(c => c.Recurring).Select(c => c.TypeName)), StringComparer.Ordinal);
        var firstByName = new Dictionary<string, JobCandidate>(StringComparer.Ordinal);
        var valid = new List<JobCandidate>();

        foreach (JobCandidate job in sorted)
        {
            bool ok = true;
            void Report(DiagnosticDescriptor descriptor, LocationInfo? at, params object?[] args)
            {
                context.ReportDiagnostic(Diagnostic.Create(descriptor, (at ?? job.Attribute).ToLocation(), args));
                ok = false;
            }

            if (markedTwice.Contains(job.TypeName))
            {
                // Reported once, on the [RecurringJob] attribute; the class isn't registered.
                if (job.Recurring)
                {
                    Report(Diagnostics.BothAttributes, null, job.DisplayName);
                }

                continue;
            }

            if (!job.ImplementsJob)
            {
                Report(Diagnostics.NotAJob, null, job.DisplayName);
            }

            if (job.Kind is not null)
            {
                Report(Diagnostics.InvalidJobClass, null, job.DisplayName, job.Kind);
            }

            if (!job.Accessible)
            {
                Report(Diagnostics.InaccessibleJobClass, null, job.DisplayName);
            }
            else if (job.Kind is null && !job.HasPublicConstructor)
            {
                Report(Diagnostics.NoPublicConstructor, null, job.DisplayName);
            }

            if (job.CronError is not null)
            {
                Report(Diagnostics.InvalidCron, job.CronArgument, job.Cron ?? "", job.DisplayName, job.CronError);
            }

            if (job.NameIsSet && job.JobName.Trim().Length == 0)
            {
                Report(Diagnostics.InvalidAttributeValue, job.NameArgument, job.DisplayName, "Name can't be empty");
            }
            else if (firstByName.TryGetValue(job.JobName, out JobCandidate? first))
            {
                Report(Diagnostics.DuplicateJobName, job.NameArgument, job.JobName, first.DisplayName);
            }
            else
            {
                firstByName.Add(job.JobName, job);
            }

            if (job.MaxAttempts < 1)
            {
                Report(Diagnostics.InvalidAttributeValue, job.MaxAttemptsArgument, job.DisplayName,
                    $"MaxAttempts is {job.MaxAttempts}, but must be at least 1 (1 means no retries)");
            }

            if (job.TimeoutSeconds < 0)
            {
                Report(Diagnostics.InvalidAttributeValue, job.TimeoutArgument, job.DisplayName,
                    $"TimeoutSeconds is {job.TimeoutSeconds}, but can't be negative (0 means no timeout)");
            }

            if (ok)
            {
                valid.Add(job);
            }
        }

        context.AddSource("NovisGeneratedJobs.g.cs", SourceText.From(Generate(valid, assemblyName), Encoding.UTF8));
    }

    internal static string Generate(IReadOnlyList<JobCandidate> jobs, string assemblyName)
    {
        string version = typeof(JobGenerator).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
        var source = new StringBuilder()
            .AppendLine("// <auto-generated/>")
            .AppendLine("#nullable enable")
            .AppendLine()
            .AppendLine("namespace Novis")
            .AppendLine("{")
            .AppendLine($"    /// <summary>The jobs in {Xml(assemblyName)}, found at compile time by the Novis source generator.</summary>")
            .AppendLine($"    [global::System.CodeDom.Compiler.GeneratedCode(\"Novis.Generators\", \"{version}\")]")
            .AppendLine("    internal static class NovisGeneratedJobs")
            .AppendLine("    {")
            .AppendLine("        /// <summary>")
            .AppendLine($"        /// Registers every class in {Xml(assemblyName)} marked with [RecurringJob] or [Job]:")
            .AppendLine("        /// <list type=\"bullet\">");
        foreach (JobCandidate job in jobs.OrderBy(j => j.JobName, StringComparer.Ordinal))
        {
            source.AppendLine($"        /// <item><description>{Xml(job.JobName)} ({Xml(job.DisplayName)})</description></item>");
        }

        source
            .AppendLine("        /// </list>")
            .AppendLine("        /// </summary>")
            .AppendLine("        public static global::Novis.NovisBuilder AddJobs(this global::Novis.NovisBuilder builder)")
            .AppendLine("        {");
        foreach (JobCandidate job in jobs.OrderBy(j => j.JobName, StringComparer.Ordinal))
        {
            source.AppendLine($"            builder.AddJob<{job.TypeName}>();");
        }

        return source
            .AppendLine("            return builder;")
            .AppendLine("        }")
            .AppendLine("    }")
            .AppendLine("}")
            .ToString();
    }

    private static string Xml(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
}

/// <summary>What the generator needs from one job class; value-equal, so unchanged classes are cached.</summary>
internal sealed record JobCandidate(
    string TypeName,
    string DisplayName,
    string JobName,
    bool NameIsSet,
    bool Recurring,
    string? Cron,
    string? CronError,
    int MaxAttempts,
    int TimeoutSeconds,
    bool ImplementsJob,
    string? Kind,
    bool Accessible,
    bool HasPublicConstructor,
    LocationInfo Attribute,
    LocationInfo? CronArgument,
    LocationInfo? NameArgument,
    LocationInfo? MaxAttemptsArgument,
    LocationInfo? TimeoutArgument);

/// <summary>A source location without a reference to the syntax tree, so it can be cached.</summary>
internal sealed record LocationInfo(string FilePath, TextSpan Span, LinePositionSpan LineSpan)
{
    private static readonly LocationInfo None = new("", default, default);

    public Location ToLocation() => FilePath.Length == 0 ? Location.None : Location.Create(FilePath, Span, LineSpan);

    public static LocationInfo From(Location? location) => Optional(location) ?? None;

    /// <summary>The location, or null when there's none in source (an argument that isn't written).</summary>
    public static LocationInfo? Optional(Location? location) =>
        location is { IsInSource: true } ? new(location.SourceTree!.FilePath, location.SourceSpan, location.GetLineSpan().Span) : null;
}
