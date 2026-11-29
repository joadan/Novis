using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;

namespace Novis.Dashboard.WebAssembly.Hosting;

/// <summary>
/// The published WebAssembly app, embedded in this assembly, and the dashboard's stylesheet (embedded
/// in the components assembly). Files are kept Brotli-compressed where publish compressed them and
/// decompressed only for a browser that doesn't accept Brotli.
/// </summary>
internal sealed class DashboardAppFiles
{
    public const string IndexPath = "index.html";
    public const string StylesheetPath = "novis-dashboard.css";

    private const string PlainPrefix = "app/";
    private const string BrotliPrefix = "app.br/";

    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    private readonly FrozenDictionary<string, AppFile> _files;
    private readonly ConcurrentDictionary<string, AppFile> _indexByBase = new(StringComparer.Ordinal);

    private DashboardAppFiles(FrozenDictionary<string, AppFile> files) => _files = files;

    public static DashboardAppFiles Instance { get; } = Load();

    /// <summary>The files by path relative to the dashboard's base, such as <c>_framework/dotnet.js</c>.</summary>
    public IReadOnlyCollection<string> Paths => _files.Keys;

    public bool TryGet(string path, out AppFile file) => _files.TryGetValue(path, out file!);

    /// <summary>The app's page, with its base address set to <paramref name="baseHref"/> (ending in a slash).</summary>
    public AppFile Index(string baseHref) => _indexByBase.GetOrAdd(baseHref, CreateIndex);

    private AppFile CreateIndex(string baseHref)
    {
        AppFile template = _files[IndexPath];
        string stylesheetVersion = _files[StylesheetPath].ETag.Trim('"');
        string html = Encoding.UTF8.GetString(template.Plain)
            .Replace("<base href=\"/\" />", $"<base href=\"{HtmlEncoder.Default.Encode(baseHref)}\" />", StringComparison.Ordinal)
            .Replace($"href=\"{StylesheetPath}\"", $"href=\"{StylesheetPath}?v={stylesheetVersion}\"", StringComparison.Ordinal);
        return AppFile.Create(template.ContentType, Encoding.UTF8.GetBytes(html), compressed: null);
    }

    private static DashboardAppFiles Load()
    {
        Assembly assembly = typeof(DashboardAppFiles).Assembly;
        var files = new Dictionary<string, AppFile>(StringComparer.Ordinal);
        foreach (string name in assembly.GetManifestResourceNames())
        {
            bool compressed = name.StartsWith(BrotliPrefix, StringComparison.Ordinal);
            if (!compressed && !name.StartsWith(PlainPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            // MSBuild writes the folder part with the build machine's separator.
            string path = name[(compressed ? BrotliPrefix : PlainPrefix).Length..].Replace('\\', '/');
            byte[] content = Read(assembly, name);
            files[path] = compressed
                ? AppFile.Create(ContentType(path), plain: null, compressed: content)
                : AppFile.Create(ContentType(path), content, compressed: null);
        }

        // The stylesheet comes from the components assembly, as for the Blazor Server dashboard.
        files[StylesheetPath] = AppFile.Create(
            "text/css; charset=utf-8",
            Read(typeof(IJobDashboardClient).Assembly, "Novis.Dashboard.novis-dashboard.css"),
            compressed: null);

        if (!files.ContainsKey(IndexPath))
        {
            throw new InvalidOperationException("The Novis WebAssembly dashboard's files are missing from the assembly.");
        }

        return new DashboardAppFiles(files.ToFrozenDictionary(StringComparer.Ordinal));
    }

    private static string ContentType(string path) =>
        path.EndsWith(".html", StringComparison.Ordinal) ? "text/html; charset=utf-8"
        : ContentTypes.TryGetContentType(path, out string? type) ? type
        : "application/octet-stream";

    private static byte[] Read(Assembly assembly, string name)
    {
        using Stream stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Resource {name} is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}

/// <summary>One file: its content type, an ETag of its content, and its bytes, plain and/or Brotli-compressed.</summary>
internal sealed class AppFile
{
    private readonly Lazy<byte[]> _plain;

    private AppFile(string contentType, string etag, Lazy<byte[]> plain, byte[]? compressed)
    {
        ContentType = contentType;
        ETag = etag;
        _plain = plain;
        Compressed = compressed;
    }

    public string ContentType { get; }

    public string ETag { get; }

    /// <summary>The Brotli-compressed bytes, or null when only the plain file is embedded.</summary>
    public byte[]? Compressed { get; }

    /// <summary>The file as published; decompressed on first use when only the compressed copy is embedded.</summary>
    public byte[] Plain => _plain.Value;

    public static AppFile Create(string contentType, byte[]? plain, byte[]? compressed)
    {
        byte[] hashed = compressed ?? plain ?? throw new ArgumentException("A file needs content.");
        string etag = $"\"{Convert.ToHexStringLower(SHA256.HashData(hashed))[..16]}\"";
        Lazy<byte[]> lazyPlain = plain is not null ? new Lazy<byte[]>(plain) : new Lazy<byte[]>(() => Decompress(compressed!));
        return new AppFile(contentType, etag, lazyPlain, compressed);
    }

    public async Task WriteAsync(HttpContext context)
    {
        HttpResponse response = context.Response;
        response.Headers.ETag = ETag;
        // Revalidated on every load, so an upgraded host serves the new app at once; unchanged files are a 304.
        response.Headers.CacheControl = "no-cache";
        if (Compressed is not null)
        {
            response.Headers.Vary = HeaderNames.AcceptEncoding;
        }

        if (context.Request.Headers.IfNoneMatch == ETag)
        {
            response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }

        byte[] body = Plain;
        if (Compressed is not null && AcceptsBrotli(context.Request))
        {
            response.Headers.ContentEncoding = "br";
            body = Compressed;
        }

        response.ContentType = ContentType;
        response.ContentLength = body.Length;
        if (!HttpMethods.IsHead(context.Request.Method))
        {
            await response.Body.WriteAsync(body, context.RequestAborted).ConfigureAwait(false);
        }
    }

    private static bool AcceptsBrotli(HttpRequest request)
    {
        foreach (string? header in request.Headers.AcceptEncoding)
        {
            foreach (string coding in (header ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = coding.Split(';', StringSplitOptions.TrimEntries);
                if (parts[0].Equals("br", StringComparison.OrdinalIgnoreCase)
                    && !parts.Skip(1).Any(p => p.Replace(" ", "", StringComparison.Ordinal) is "q=0" or "q=0.0" or "q=0.00" or "q=0.000"))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static byte[] Decompress(byte[] compressed)
    {
        using var input = new BrotliStream(new MemoryStream(compressed), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }
}
