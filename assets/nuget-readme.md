# Novis

Recurring jobs for .NET, declared on the class that runs them. Novis runs each occurrence once
across all your instances, with retries, timeouts and time zones, and a live dashboard to watch it.

**Docs and a live demo:** https://joadan.github.io/Novis/

> Novis is in preview. Its APIs may change before 1.0.

## A job

```csharp
[RecurringJob("0 */5 * * * *", Name = "send-digest", MaxAttempts = 3)]
public sealed class SendDigestJob(IMailer mailer) : IJob
{
    public async Task ExecuteAsync(JobContext context, CancellationToken cancellationToken)
    {
        int sent = await mailer.SendDigestsAsync(cancellationToken);
        context.ReportProgress(100, $"Sent {sent} digests");
    }
}
```

Cron expressions have six fields, starting with seconds.

## Setup

```csharp
builder.Services.AddNovis(novis => novis
    .UseSqlServerStore(builder.Configuration.GetConnectionString("Novis")!)
    .AddJobs()); // generated from your job classes
builder.Services.AddNovisDashboard();
// ...
app.MapNovisDashboard("/novis");
```

## Packages

| Package | For |
| --- | --- |
| `Novis` | Jobs, the scheduler and worker, the in-memory store, and the source generator. |
| `Novis.EntityFrameworkCore.SqlServer`, `.PostgreSql`, `.Sqlite` | A store in your database. |
| `Novis.Dashboard.Server` | The dashboard, served with Blazor Server. |
| `Novis.Dashboard.WebAssembly` | The dashboard as a WebAssembly app, for hosts without Blazor. |
| `Novis.AspNetCore` | The HTTP API, with live events over server-sent events. |
| `Novis.Client` | A typed .NET client for the HTTP API. |

`Novis.EntityFrameworkCore` and `Novis.Dashboard.Components` are dependencies of the packages above.

## License

MIT. Source, issues and the changelog: https://github.com/joadan/Novis
