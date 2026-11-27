using Microsoft.Extensions.Hosting;

namespace Novis.EntityFrameworkCore.Storage;

/// <summary>Migrates the database at startup, for <see cref="NovisEntityFrameworkCoreOptions.MigrateOnStartup"/>.</summary>
internal sealed class NovisMigrationService(IServiceProvider services) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => services.MigrateNovisDatabaseAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
