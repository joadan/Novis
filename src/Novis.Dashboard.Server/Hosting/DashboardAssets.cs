using System.Security.Cryptography;

using Microsoft.AspNetCore.Http;

namespace Novis.Dashboard.Server.Hosting;

/// <summary>The dashboard's stylesheet, embedded in the assembly and served by the dashboard itself.</summary>
internal static class DashboardAssets
{
    public const string StylesheetPath = "novis-dashboard.css";

    private static readonly Lazy<(byte[] Content, string ETag)> Stylesheet = new(static () =>
    {
        using Stream stream = typeof(DashboardAssets).Assembly.GetManifestResourceStream("Novis.Dashboard.Server.novis-dashboard.css")
            ?? throw new InvalidOperationException("The dashboard stylesheet is missing from the assembly.");
        using MemoryStream buffer = new();
        stream.CopyTo(buffer);
        byte[] content = buffer.ToArray();
        return (content, $"\"{Convert.ToHexStringLower(SHA256.HashData(content))[..16]}\"");
    });

    /// <summary>A short content hash, appended to the stylesheet URL so browsers refetch it after an upgrade.</summary>
    public static string Version => Stylesheet.Value.ETag.Trim('"');

    public static async Task ServeStylesheetAsync(HttpContext context)
    {
        (byte[] content, string etag) = Stylesheet.Value;
        context.Response.Headers.ETag = etag;
        context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        if (context.Request.Headers.IfNoneMatch == etag)
        {
            context.Response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }

        context.Response.ContentType = "text/css; charset=utf-8";
        await context.Response.Body.WriteAsync(content).ConfigureAwait(false);
    }
}
