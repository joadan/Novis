using Novis;
using Novis.Samples.Jobs;

// The worker service of the two-process setup: it has the jobs, schedules them, and runs them. It
// serves no pages; the admin app (samples/Novis.Samples.Admin) shows them, through the same database.

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder.Services.AddNovis(novis => novis
    .UseSqliteStore(SampleDatabase.ConnectionString(builder.Configuration), configure: o => o.MigrateOnStartup = true)
    .AddSampleJobs());

builder.Services.Configure<NovisOptions>(o => o.Roles = NovisRoles.Scheduler | NovisRoles.Worker);

builder.Build().Run();
