using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Linq;
using static Soenneker.Gdelt.Runners.OpenApiClient.Utils.OpenApi;
using System.Text.RegularExpressions;

namespace Soenneker.Gdelt.Runners.OpenApiClient.Utils;

internal sealed class ReferenceSource(ILogger<ReferenceSource> logger, IConfiguration configuration)
{
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All
    })
    {
        DefaultRequestHeaders =
        {
            { "Accept", "application/json, text/html, */*" }
        },
        Timeout = TimeSpan.FromSeconds(30),
        MaxResponseContentBufferSize = 32 * 1024 * 1024
    };

    private static readonly string[] Articles =
    [
        "gdelt-doc-2-0-api-debuts", "gdelt-geo-2-0-api-debuts", "announcing-the-gdelt-context-2-0-api",
        "gdelt-2-0-television-api-debuts", "television-2-0-ai-api-debuts"
    ];

    internal async Task<JsonObject> Load(CancellationToken token)
    {
        var root = new Uri(configuration["Gdelt:ClientGenerationUrl"] ?? "https://blog.gdeltproject.org/");
        var paths = new JsonObject();
        foreach (string slug in Articles)
            Add(paths, await Get(new Uri(root, slug + "/"), token));
        if (paths.Count != Articles.Length)
            throw new InvalidDataException("Incomplete GDELT reference.");
        return Build(paths);
    }

    internal static void Add(JsonObject paths, string html)
    {
        // Articles cross-link to other APIs. Identify the main endpoint by its usage in examples.
        var route = Regex.Matches(html, @"https?://api\.gdeltproject\.org(/api/v\d+/[\w-]+/[\w-]+)", RegexOptions.IgnoreCase)
            .GroupBy(m => m.Groups[1].Value.ToLowerInvariant()).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key
            ?? throw new InvalidDataException("No GDELT endpoint found.");
        var names = new JsonArray();
        int depth = 0;
        int? level = null;
        foreach (Match match in Regex.Matches(html, @"(?i:</?(?:ul|ol)\b[^>]*>)|<li>\s*<strong>([A-Z][A-Z0-9_/]+)\.?</strong>"))
        {
            if (!match.Groups[1].Success)
            {
                depth += match.Value[1] == '/' ? -1 : 1;
                continue;
            }
            foreach (string key in match.Groups[1].Value.ToLowerInvariant().Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (key == "query")
                    level = depth;
                if (level != depth || names.Any(p => p!["name"]!.ToString() == key))
                    continue;
                string kind = key is "maxrecords" or "maxpoints" or "timelinesmooth" ? "integer" : "string";
                var schema = Type(kind);
                if (key == "format")
                    schema["default"] = html.Contains("<strong>GeoJSON</strong>", StringComparison.OrdinalIgnoreCase) ? "geojson" : "json";
                names.Add((JsonNode)Parameter(key, "query", schema, key == "query"));
            }
        }
        if (!new[] {"query","mode","format"}.All(key => names.Any(p => p!["name"]!.ToString() == key)))
            throw new InvalidDataException($"Missing GDELT parameters for {route}.");
        paths.Add(route, new JsonObject { ["get"] = Operation("Search" + route.Split('/').Last(), Ref("SearchResponse"), names) });
    }

    internal static JsonObject Build(JsonObject paths)
    {
        var article = new JsonObject();
        foreach (string field in new[] {"url", "url_mobile", "title", "seendate", "socialimage", "domain", "language", "sourcecountry", "snippet"})
            article[field] = Type("string");
        var schemas = new JsonObject
        {
            ["Article"] = Model(article),
            ["Timeline"] = Model(new() { ["series"] = Type("string"), ["data"] = ArrayOf(Model(new()
                { ["date"] = Type("string"), ["value"] = Type("number"), ["norm"] = Type("number") })) }),
            ["Feature"] = Model(new() { ["type"] = Type("string"), ["properties"] = Type("object"), ["geometry"] = Type("object") }),
            ["SearchResponse"] = Model(new()
            {
                ["articles"] = ArrayOf(Ref("Article")), ["timeline"] = ArrayOf(Ref("Timeline")), ["features"] = ArrayOf(Ref("Feature")),
                ["type"] = Type("string"), ["query_details"] = Type("object"), ["clips"] = ArrayOf(Type("object")),
                ["images"] = ArrayOf(Type("object")), ["sentences"] = ArrayOf(Type("object"))
            })
        };
        return Document(paths, schemas);
    }

    private async Task<string> Get(Uri uri, CancellationToken token)
    {
        for (int attempt = 1; ; attempt++)
        {
            TimeSpan delay = TimeSpan.FromSeconds(Math.Pow(2, attempt) + Random.Shared.NextDouble());
            try
            {
                using HttpResponseMessage response = await Client.GetAsync(uri, token);
                if (response.Headers.RetryAfter is { } retry)
                    delay = retry.Delta ?? retry.Date - DateTimeOffset.UtcNow ?? delay;
                response.EnsureSuccessStatusCode();
                string text = await response.Content.ReadAsStringAsync(token);
                if (string.IsNullOrWhiteSpace(text))
                    throw new InvalidDataException($"Incomplete documentation at {uri}.");
                return text;
            }
            catch (Exception e) when (attempt < 4 && !token.IsCancellationRequested && e is
                (HttpRequestException { StatusCode: null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError }
                or TaskCanceledException or InvalidDataException))
            {
                if (delay > TimeSpan.FromMinutes(2))
                    throw;
                logger.LogWarning(e, "Retrying {Page} after attempt {Attempt}", uri, attempt);
                await Task.Delay(delay > TimeSpan.Zero ? delay : TimeSpan.FromSeconds(1), token);
            }
        }
    }
}










