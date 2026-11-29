Novis runs background jobs in .NET apps. A job is a class that implements `IJob`. An attribute says
when it runs, and Novis does the rest: it schedules each occurrence, runs it once across all your
instances, retries it if it fails, and shows it all on a live dashboard.

> **Novis is in preview.** Its packages are on [NuGet](https://www.nuget.org/packages/Novis) as
> prereleases, and APIs may change before 1.0. The [changelog](https://github.com/joadan/Novis/blob/master/CHANGELOG.md)
> lists what each release changed.

## Install

```powershell
dotnet add package Novis --prerelease
```

Add a store and a dashboard as you need them, for example:

```powershell
dotnet add package Novis.EntityFrameworkCore.SqlServer --prerelease
dotnet add package Novis.Dashboard.Server --prerelease
```

All Novis packages share one version, so keep them on the same one.

## Packages

| Package | What it's for |
| --- | --- |
| `Novis` | Jobs, the scheduler and worker, and the in-memory store. Includes the source generator. |
| `Novis.EntityFrameworkCore.SqlServer`, `.PostgreSql`, `.Sqlite` | A store in your database. See [Storage](docs/storage). |
| `Novis.Dashboard.Server` | The dashboard, served by your ASP.NET Core app with Blazor Server. |
| `Novis.Dashboard.WebAssembly` | The same dashboard as a WebAssembly app, for hosts that don't use Blazor. |
| `Novis.AspNetCore` | The HTTP API. See [HTTP API](docs/http-api). |
| `Novis.Client` | A typed .NET client for the HTTP API. |

## Write a job

A job is a class that implements `IJob`, marked with `[RecurringJob]` and a cron expression. Novis
cron expressions have six fields, starting with **seconds**: this one runs every five minutes.

```csharp
using Novis;

[RecurringJob("0 */5 * * * *", Name = "send-digest", Queue = "mail")]
public sealed class SendDigestJob(IMailer mailer, ILogger<SendDigestJob> logger) : IJob
{
    public async Task ExecuteAsync(JobContext context, CancellationToken cancellationToken)
    {
        int sent = await mailer.SendDigestsAsync(cancellationToken);
        logger.LogInformation("Sent {Count} digests", sent);
    }
}
```

Each run gets a new instance from a fresh DI scope, so constructor injection works as usual,
including scoped services such as a `DbContext`.

## Add Novis to your app

```csharp
using Novis;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddNovis(novis => novis
    .UseInMemoryStore()
    .AddJobs());

var app = builder.Build();
app.Run();
```

`AddJobs()` is written by Novis's source generator. It registers every `[RecurringJob]` and `[Job]`
class in your project, and the build fails if one of them is wrong, for example a cron expression
that doesn't parse (see [Jobs](docs/jobs#checked-at-build-time)).

`AddNovis` runs all three roles in your app: the **scheduler** creates a run for each occurrence,
the **worker** runs it, and the **dashboard** role keeps the dashboard live. [Hosting](docs/hosting)
shows how to split them across processes.

## Add the dashboard

With `Novis.Dashboard.Server`:

```csharp
using Novis.Dashboard.Server;

builder.Services.AddNovisDashboard();
// ...
app.MapNovisDashboard("/novis");
```

Open `/novis` and you'll see your jobs, their next runs, live progress and log output, and the
history. In the Development environment anyone may open it; elsewhere [set who may](docs/dashboard#who-may-see-it).

To see what it looks like without writing any code, open the [live demo](demo/). It runs Novis,
with a few sample jobs, in your browser.

## Use a database

The in-memory store forgets everything when the app stops, and only the roles in that process share
it. For production, keep Novis in your database:

```csharp
builder.Services.AddNovis(novis => novis
    .UseSqlServerStore(builder.Configuration.GetConnectionString("Novis")!,
        configure: o => o.MigrateOnStartup = true)
    .AddJobs());
```

Novis keeps its tables in their own `novis` schema with their own migrations, so it can share a
database with your app. [Storage](docs/storage) covers PostgreSQL, SQLite, and applying migrations
yourself.

## Next

- [Jobs](docs/jobs): progress, logging, retries, timeouts, and jobs that only run when triggered.
- [Schedules](docs/schedules): cron, time zones, and changing a schedule without a deploy.
- [Hosting](docs/hosting): running workers in a service and the dashboard in an admin app.
