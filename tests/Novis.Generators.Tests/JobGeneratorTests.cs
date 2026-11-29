using System.Reflection;
using System.Runtime.Loader;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;

using Novis.Jobs;

namespace Novis.Generators.Tests;

public sealed class JobGeneratorTests
{
    private const string Usings = """
        using System.Threading;
        using System.Threading.Tasks;
        using Novis;

        """;

    private static string Job(string attribute, string declaration = "public sealed class {0} : IJob", string name = "SampleJob") =>
        Usings + attribute + "\n" + string.Format(declaration, name) + """

        {
            public Task ExecuteAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
        }
        """;

    [Fact]
    public void Registers_every_job_class_sorted_by_job_name()
    {
        GeneratorResult result = GeneratorHarness.Run(
            Job("""[RecurringJob("0 */5 * * * *", Name = "send-digest")]""", name: "SendDigestJob"),
            Job("""[Job(Name = "rebuild-index", Queue = "maintenance")]""", name: "RebuildIndexJob"),
            Job("""[RecurringJob("*/30 * * * * *")]""", "internal sealed class {0} : IJob", "PurgeJob"));

        Assert.Empty(result.Diagnostics);
        Assert.Empty(result.CompileErrors);
        Assert.NotNull(result.Source);
        string[] registrations = [.. result.Source.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("builder.AddJob<", StringComparison.Ordinal))];
        Assert.Equal(
            [
                "builder.AddJob<global::PurgeJob>();",
                "builder.AddJob<global::RebuildIndexJob>();",
                "builder.AddJob<global::SendDigestJob>();",
            ],
            registrations);
    }

    [Fact]
    public void Generated_AddJobs_registers_the_jobs_with_their_attribute_values()
    {
        string source = Job("""[RecurringJob("0 0 6 * * MON-FRI", Name = "send-report", TimeZone = "Europe/Stockholm", MaxAttempts = 3)]""", name: "SendReportJob")
            + "\n" + Job("""[Job(Description = "Runs on demand")]""", name: "OnDemandJob").Replace(Usings, "");

        IReadOnlyList<JobDefinition> definitions = RunAddJobs(source);

        Assert.Collection(
            definitions.OrderBy(d => d.Name, StringComparer.Ordinal),
            d =>
            {
                Assert.Equal("OnDemandJob", d.Name);
                Assert.Null(d.Cron);
                Assert.Equal("Runs on demand", d.Description);
            },
            d =>
            {
                Assert.Equal("send-report", d.Name);
                Assert.Equal("0 0 6 * * MON-FRI", d.Cron);
                Assert.Equal("Europe/Stockholm", d.TimeZoneId);
                Assert.Equal(3, d.Retry.MaxAttempts);
            });
    }

    [Fact]
    public void Generates_nothing_without_job_classes()
    {
        GeneratorResult result = GeneratorHarness.Run("public sealed class NotAJob { }");

        Assert.Null(result.Source);
        Assert.Empty(result.Diagnostics);
    }

    [Theory]
    [InlineData("0 */5 * * *")] // five fields: Novis cron has seconds
    [InlineData("61 * * * * *")]
    [InlineData("* * * * * BLURSDAY")]
    [InlineData("")]
    public void Reports_an_invalid_cron_expression_on_its_argument(string cron)
    {
        GeneratorResult result = GeneratorHarness.Run(Job($"""[RecurringJob("{cron}")]"""));

        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("NOVIS001", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("SampleJob", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Equal($"\"{cron}\"", result.TextAt(diagnostic));
    }

    [Fact]
    public void Explains_a_five_field_expression()
    {
        Assert.StartsWith("it has 5 fields, but Novis cron expressions have 6, starting with seconds", JobGenerator.CheckCron("*/5 * * * *"), StringComparison.Ordinal);
    }

    [Fact]
    public void Accepts_what_the_scheduler_accepts()
    {
        foreach (string cron in new[] { "0 */5 * * * *", "0 0 6 * * MON-FRI", "0 0 0 L * *", "0 0 12 ? * 2#1", "@daily" })
        {
            Assert.Null(JobGenerator.CheckCron(cron));
        }
    }

    [Fact]
    public void Reports_a_duplicate_job_name_and_registers_the_first()
    {
        GeneratorResult result = GeneratorHarness.Run(
            Job("""[Job(Name = "import")]""", name: "FirstImportJob"),
            Job("""[RecurringJob("0 0 * * * *", Name = "import")]""", name: "SecondImportJob"));

        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("NOVIS002", diagnostic.Id);
        Assert.Contains("FirstImportJob", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Contains("global::FirstImportJob", result.Source, StringComparison.Ordinal);
        Assert.DoesNotContain("global::SecondImportJob", result.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void Default_names_from_classes_in_different_namespaces_collide()
    {
        GeneratorResult result = GeneratorHarness.Run(
            Usings + "namespace A { [Job] public sealed class ImportJob : IJob { public Task ExecuteAsync(JobContext c, CancellationToken t) => Task.CompletedTask; } }",
            Usings + "namespace B { [Job] public sealed class ImportJob : IJob { public Task ExecuteAsync(JobContext c, CancellationToken t) => Task.CompletedTask; } }");

        Assert.Equal(["NOVIS002"], result.Ids);
    }

    [Theory]
    [InlineData("public sealed class {0}", "NOVIS003")]
    [InlineData("public abstract class {0} : IJob", "NOVIS004")]
    [InlineData("public sealed class {0}<T> : IJob", "NOVIS004")]
    public void Reports_a_class_Novis_cannot_create(string declaration, string id)
    {
        GeneratorResult result = GeneratorHarness.Run(Job("[Job]", declaration));

        Assert.Equal([id], result.Ids);
        Assert.Empty(result.CompileErrors);
    }

    [Fact]
    public void Reports_a_private_nested_job_class()
    {
        GeneratorResult result = GeneratorHarness.Run(Usings + """
            public static class Outer
            {
                [Job]
                private sealed class HiddenJob : IJob
                {
                    public Task ExecuteAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
                }
            }
            """);

        Assert.Equal(["NOVIS005"], result.Ids);
        Assert.Empty(result.CompileErrors);
    }

    [Fact]
    public void Reports_a_job_class_without_a_public_constructor()
    {
        GeneratorResult result = GeneratorHarness.Run(Usings + """
            [Job]
            public sealed class LockedJob : IJob
            {
                private LockedJob() { }
                public Task ExecuteAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
            }
            """);

        Assert.Equal(["NOVIS006"], result.Ids);
    }

    [Theory]
    [InlineData("""[Job(Name = " ")]""", "\" \"")]
    [InlineData("[Job(MaxAttempts = 0)]", "0")]
    [InlineData("[Job(TimeoutSeconds = -5)]", "-5")]
    public void Reports_an_invalid_attribute_value_on_its_argument(string attribute, string value)
    {
        GeneratorResult result = GeneratorHarness.Run(Job(attribute));

        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("NOVIS007", diagnostic.Id);
        Assert.EndsWith(value, result.TextAt(diagnostic), StringComparison.Ordinal);
    }

    [Fact]
    public void Reports_a_class_marked_with_both_attributes_once()
    {
        GeneratorResult result = GeneratorHarness.Run(Job("""
            [Job]
            [RecurringJob("0 0 * * * *")]
            """));

        Assert.Equal(["NOVIS008"], result.Ids);
        Assert.DoesNotContain("global::SampleJob", result.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void Leaves_invalid_jobs_out_and_keeps_the_valid_ones()
    {
        GeneratorResult result = GeneratorHarness.Run(
            Job("""[RecurringJob("not cron")]""", name: "BrokenJob"),
            Job("""[RecurringJob("0 0 * * * *")]""", name: "WorkingJob"));

        Assert.Equal(["NOVIS001"], result.Ids);
        Assert.Empty(result.CompileErrors);
        Assert.Contains("global::WorkingJob", result.Source, StringComparison.Ordinal);
        Assert.DoesNotContain("global::BrokenJob", result.Source, StringComparison.Ordinal);
    }

    // Compiles the source with the generated code, loads it, and calls its AddJobs().
    private static IReadOnlyList<JobDefinition> RunAddJobs(string source)
    {
        var compilation = CSharpCompilation.Create(
            "AddJobsTest" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source)],
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Where(p => p.Length > 0).Select(p => MetadataReference.CreateFromFile(p)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        CSharpGeneratorDriver.Create(new JobGenerator()).RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out _);

        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = updated.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));

        var context = new AssemblyLoadContext(null, isCollectible: true);
        try
        {
            image.Position = 0;
            Assembly assembly = context.LoadFromStream(image);
            MethodInfo addJobs = assembly.GetType("Novis.NovisGeneratedJobs", throwOnError: true)!.GetMethod("AddJobs")!;

            var services = new ServiceCollection();
            addJobs.Invoke(null, [new NovisBuilder(services)]);
            return [.. services.Select(s => s.ImplementationInstance).OfType<JobRegistration>().Select(r => r.Definition)];
        }
        finally
        {
            context.Unload();
        }
    }
}
