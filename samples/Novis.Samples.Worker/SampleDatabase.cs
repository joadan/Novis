namespace Novis;

/// <summary>Where the two sample processes meet: one SQLite file, the same for both.</summary>
internal static class SampleDatabase
{
    /// <summary>
    /// <c>ConnectionStrings:Novis</c> if set; otherwise a file in the temp folder, so both processes
    /// find it whatever folder they are started from.
    /// </summary>
    public static string ConnectionString(IConfiguration configuration) =>
        configuration.GetConnectionString("Novis")
        ?? $"Data Source={Path.Combine(Path.GetTempPath(), "novis-sample.db")}";
}
