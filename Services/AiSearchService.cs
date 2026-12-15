using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace aspnet_postgres_ai.Services
{
    /// <summary>
    /// Port of the reference AI search pipeline: understand the query, retrieve
    /// context (live BR.de traffic data for Bavaria traffic questions, otherwise
    /// Tavily web search) and synthesise an HTML answer with the configured LLM.
    /// </summary>
    public class AiSearchService
    {
        public const string HttpClientName = "search";

        private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        private static readonly string[] BayernKeywords =
        {
            "bayern", "bavaria", "münchen", "munich", "nürnberg", "nuremberg",
            "augsburg", "regensburg", "würzburg", "wurzburg", "ingolstadt"
        };

        private static readonly string[] TrafficKeywords =
        {
            "verkehr", "traffic", "stau", "meldung", "autobahn", "straße", "strasse",
            "road", "unfall", "accident", "br.de", "verkehrskarte", "verkehrsdaten"
        };

        private readonly LlmService _llm;
        private readonly NewsService _news;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<AiSearchService> _logger;
        private readonly ConcurrentDictionary<string, (string Result, DateTimeOffset At)> _cache = new();

        public AiSearchService(
            LlmService llm,
            NewsService news,
            IHttpClientFactory httpClientFactory,
            ILogger<AiSearchService> logger)
        {
            _llm = llm;
            _news = news;
            _httpClientFactory = httpClientFactory;
            _logger = logger;
        }

        public async Task<string> SearchAsync(string? query, CancellationToken cancellationToken = default)
        {
            var userInput = (query ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(userInput))
                throw new AiException("Missing 'query' in request body.", StatusCodes.Status400BadRequest);

            if (_cache.TryGetValue(userInput, out var entry) && DateTimeOffset.UtcNow - entry.At < CacheTtl)
                return entry.Result;

            var searchQuery = userInput;
            var understood = userInput;
            if (_llm.Configured)
            {
                understood = await UnderstandAsync(userInput, cancellationToken);
                searchQuery = understood;
            }

            var searchResults = string.Empty;
            var failed = false;

            if (IsBayernTrafficQuery($"{userInput} {understood}"))
            {
                try
                {
                    searchResults = await TrafficSearchAsync(cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "BR.de traffic fetch failed");
                    failed = true;
                    searchResults = $"Search failed: {ex.Message}";
                }
            }

            if (string.IsNullOrEmpty(searchResults) && !failed)
            {
                try
                {
                    searchResults = await TavilySearchAsync(searchQuery, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Tavily search failed");
                    failed = true;
                    searchResults = $"Search failed: {ex.Message}";
                }
            }

            var answer = await GenerateAnswerAsync(userInput, searchResults, failed, cancellationToken);
            _cache[userInput] = (answer, DateTimeOffset.UtcNow);
            return answer;
        }

        private async Task<string> UnderstandAsync(string query, CancellationToken cancellationToken)
        {
            if (!_llm.Configured)
                return query;

            var prompt =
                $"Analyze user queries: \"{query}\"\n\n" +
                "    Please complete two tasks:\n" +
                "    1. Concisely summarize what the user wants to know.\n" +
                "    2. Generate the most suitable search keywords (precise terms in either\n" +
                "        German or English, depending on the query's language).\n\n" +
                "    Format:\n" +
                "    Understanding: [Summary of user needs]\n" +
                "    Search Terms: [Best search keywords]";

            try
            {
                var response = await _llm.ChatAsync(
                    new[] { new ChatMessage("user", prompt) }, 0.7, 1, cancellationToken);

                foreach (var marker in new[] { "Search Terms：", "Search Terms:", "Search keywords：", "Search keywords:" })
                {
                    var index = response.IndexOf(marker, StringComparison.Ordinal);
                    if (index != -1)
                    {
                        var value = response[(index + marker.Length)..].Trim();
                        if (value.Length > 0)
                            return value;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Query understanding failed, using raw query");
            }

            return query;
        }

        private async Task<string> TavilySearchAsync(string query, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(_llm.TavilyKey))
                throw new InvalidOperationException("TAVILY_API_KEY is missing");

            var client = _httpClientFactory.CreateClient(HttpClientName);
            var payload = new
            {
                api_key = _llm.TavilyKey,
                query,
                search_depth = "basic",
                include_answer = true,
                include_raw_content = false,
                max_results = 5
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.tavily.com/search")
            {
                Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json")
            };

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));

            using var response = await client.SendAsync(request, timeout.Token);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                var trimmed = body.Length > 200 ? body[..200] : body;
                throw new InvalidOperationException(
                    $"Tavily HTTP {(int)response.StatusCode}{(string.IsNullOrEmpty(trimmed) ? string.Empty : $": {trimmed}")}");
            }

            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var builder = new StringBuilder();

            if (root.TryGetProperty("answer", out var answer) &&
                answer.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(answer.GetString()))
            {
                builder.Append("Comprehensive Answer:\n").Append(answer.GetString()).Append("\n\n");
            }

            if (root.TryGetProperty("results", out var results) &&
                results.ValueKind == JsonValueKind.Array &&
                results.GetArrayLength() > 0)
            {
                builder.Append("Related information:\n");
                var index = 0;
                foreach (var item in results.EnumerateArray())
                {
                    if (index >= 3)
                        break;

                    var title = item.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : string.Empty;
                    var content = item.TryGetProperty("content", out var c) ? c.GetString() ?? string.Empty : string.Empty;
                    var url = item.TryGetProperty("url", out var u) ? u.GetString() ?? string.Empty : string.Empty;
                    builder.Append($"{index + 1}. {title}\n{content}\nSource: {url}\n\n");
                    index++;
                }
            }

            var text = builder.ToString();
            return string.IsNullOrWhiteSpace(text) ? "Sorry, no relevant information was found." : text;
        }

        private async Task<string> TrafficSearchAsync(CancellationToken cancellationToken)
        {
            var data = await _news.GetAsync(false, cancellationToken);

            var builder = new StringBuilder();
            builder.Append("Bayern Verkehrslage (BR.de) - Stand: ").Append(data.Timestamp).Append('\n');
            builder.Append("Zusammenfassung: ").Append(data.Summary).Append('\n');
            builder.Append("Gesamt: ").Append(data.Total).Append(" Meldungen\n\n");

            if (data.Messages.Count == 0)
            {
                builder.Append("Keine Meldungen verfügbar.");
            }
            else
            {
                builder.Append(string.Join(
                    "\n---\n",
                    data.Messages.Select(m => $"[{m.Category}] {m.Headline}\n{m.Description}\nZeit: {m.Time}")));
            }

            return builder.ToString();
        }

        private async Task<string> GenerateAnswerAsync(
            string original, string searchResults, bool failed, CancellationToken cancellationToken)
        {
            if (!_llm.Configured)
                return $"<h3>Search results</h3><pre>{EscapeHtml(searchResults)}</pre>";

            if (failed)
            {
                var fallbackPrompt =
                    "The search API is temporarily unavailable; please answer the user's question based on existing knowledge.\n\n" +
                    $"        User's original question: {original}\n\n" +
                    "        Please provide a helpful answer in HTML format and indicate that it is based on existing knowledge.\n" +
                    "        You MUST answer in the SAME language as the user's original question above.\n" +
                    "        If the user asked in English, respond in English. If the user asked in German, respond in German.\n" +
                    "        Use proper HTML tags like <h3>, <p>, <ul>, <li>, <code>, <pre>, <strong>, <em> for formatting.";

                return await _llm.ChatAsync(
                    new[] { new ChatMessage("user", fallbackPrompt) }, 0.7, 2, cancellationToken);
            }

            var prompt =
                "Provide a complete and accurate answer to the user based on the following search results.\n\n" +
                $"    User's original question: {original}\n\n" +
                "    Search results:\n" +
                $"    {searchResults}\n\n" +
                "    Requirements:\n" +
                "    1. You MUST answer in the SAME language as the user's original question above. If the user asked in English, respond in English. If the user asked in German, respond in German. Do NOT switch languages based on the search results language.\n" +
                "    2. Synthesize search results to provide accurate and useful answers.\n" +
                "    3. For technical questions, provide specific solutions or code.\n" +
                "    4. Cite sources for key information.\n" +
                "    5. Ensure the answer is well-structured and easy to understand.\n" +
                "    6. If search results are incomplete, state this and offer supplementary suggestions.\n" +
                "    7. Format your answer using HTML tags: <h3>, <p>, <ul>, <li>, <code>, <pre>, <strong>, <em>, <a>, <blockquote>.\n" +
                "    8. Use <code> and <pre> for code snippets.\n" +
                "    9. Use <ul>/<li> for lists and <a href=\"...\"> for links.\n" +
                "    10. Do NOT include <html>, <head>, <body> tags - just the content HTML.\n" +
                "    11. Do NOT include markdown formatting - use HTML only.";

            return await _llm.ChatAsync(
                new[] { new ChatMessage("user", prompt) }, 0.7, 2, cancellationToken);
        }

        private static bool IsBayernTrafficQuery(string query)
        {
            var text = query.ToLowerInvariant();
            return BayernKeywords.Any(text.Contains) && TrafficKeywords.Any(text.Contains);
        }

        private static string EscapeHtml(string value) =>
            value.Replace("&", "&amp;")
                 .Replace("<", "&lt;")
                 .Replace(">", "&gt;")
                 .Replace("\"", "&quot;");
    }
}
