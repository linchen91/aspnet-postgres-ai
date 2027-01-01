using System.Globalization;
using System.Text.Json;
using aspnet_postgres_ai.Models;

namespace aspnet_postgres_ai.Services
{
    /// <summary>
    /// Fetches the Bavaria (BR.de) traffic news feed and maps it onto the shape the
    /// Angular news page expects. Responses are cached for two minutes so the page
    /// can be refreshed freely without hammering the upstream provider.
    /// </summary>
    public class NewsService
    {
        public const string HttpClientName = "news";

        private const string TrafficJsonUrl =
            "https://www.br.de/verkehrskarte/verkehrsdaten/verkehrsmeldungen.json";

        private const string UserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
            "(KHTML, like Gecko) Chrome/58.0.3029.110 Safari/537.3";

        private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(120);

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<NewsService> _logger;
        private readonly object _gate = new();

        private NewsResponseDto? _cache;
        private DateTimeOffset _cacheAt = DateTimeOffset.MinValue;

        public NewsService(IHttpClientFactory httpClientFactory, ILogger<NewsService> logger)
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;
        }

        public async Task<NewsResponseDto> GetAsync(bool force, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!force && _cache != null && DateTimeOffset.UtcNow - _cacheAt < CacheTtl)
                    return _cache;
            }

            var data = await FetchLiveAsync(cancellationToken);

            lock (_gate)
            {
                _cache = data;
                _cacheAt = DateTimeOffset.UtcNow;
            }

            return data;
        }

        /// <summary>
        /// Pre-warms the two-minute traffic cache at startup so the first request
        /// is served instantly, mirroring the Python reference app's preload_cache.
        /// Failures are logged and ignored; the first request will fetch live.
        /// </summary>
        public async Task PreloadAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                var data = await GetAsync(force: true, cancellationToken);
                _logger.LogInformation("Traffic cache pre-warmed: {Count} messages", data.Total);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Traffic cache pre-warm failed - first request will fetch live");
            }
        }

        private async Task<NewsResponseDto> FetchLiveAsync(CancellationToken cancellationToken)
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);

            using var request = new HttpRequestMessage(HttpMethod.Get, TrafficJsonUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");

            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"BR.de returned HTTP {(int)response.StatusCode}");

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            var parsed = Parse(document.RootElement);
            _logger.LogInformation("Traffic news fetched: {Count} messages", parsed.Total);
            return parsed;
        }

        private static NewsResponseDto Parse(JsonElement raw)
        {
            var messages = new List<NewsMessageDto>();

            if (raw.ValueKind == JsonValueKind.Object &&
                raw.TryGetProperty("bmtKategorien", out var categories) &&
                categories.ValueKind == JsonValueKind.Array)
            {
                foreach (var category in categories.EnumerateArray())
                {
                    var categoryTitle = GetString(category, "titel");
                    var categoryId = GetString(category, "kategorieId");

                    if (!category.TryGetProperty("meldungen", out var meldungen) ||
                        meldungen.ValueKind != JsonValueKind.Array)
                        continue;

                    foreach (var message in meldungen.EnumerateArray())
                    {
                        messages.Add(new NewsMessageDto
                        {
                            Id = GetString(message, "metasMeldungsID"),
                            Category = categoryTitle,
                            CategoryId = categoryId,
                            Headline = GetString(message, "headline"),
                            Description = GetDescription(message),
                            Time = GetString(message, "meldungsZeit"),
                            Visualization = GetString(message, "visualisierung"),
                            Lat = GetDouble(message, "lat"),
                            Lon = GetDouble(message, "lon"),
                            BothDirections = GetBool(message, "beideRichtungen")
                        });
                    }
                }
            }

            return new NewsResponseDto
            {
                Summary = GetString(raw, "verkehrslageHinweis"),
                Timestamp = GetString(raw, "exportZeitstempel"),
                Total = messages.Count,
                Messages = messages
            };
        }

        private static string GetString(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
                return string.Empty;

            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? string.Empty,
                JsonValueKind.Number => value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => string.Empty
            };
        }

        private static string GetDescription(JsonElement message)
        {
            if (!message.TryGetProperty("absatz", out var absatz))
                return string.Empty;

            if (absatz.ValueKind == JsonValueKind.Array)
            {
                var parts = new List<string>();
                foreach (var part in absatz.EnumerateArray())
                {
                    switch (part.ValueKind)
                    {
                        case JsonValueKind.String:
                            parts.Add(part.GetString() ?? string.Empty);
                            break;
                        case JsonValueKind.Number:
                            parts.Add(part.GetRawText());
                            break;
                    }
                }

                return string.Join("\n", parts);
            }

            return absatz.ValueKind == JsonValueKind.String ? absatz.GetString() ?? string.Empty : string.Empty;
        }

        private static double GetDouble(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
                return 0;

            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number))
                return number;

            if (value.ValueKind == JsonValueKind.String &&
                double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                return parsed;

            return 0;
        }

        private static bool GetBool(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
                return false;

            return value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) && parsed,
                _ => false
            };
        }
    }
}
