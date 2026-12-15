using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace aspnet_postgres_ai.Services
{
    public sealed record ChatMessage(string Role, string Content);

    /// <summary>
    /// Exception carrying the HTTP status the API should surface to the frontend.
    /// </summary>
    public sealed class AiException : Exception
    {
        public int StatusCode { get; }

        public AiException(string message, int statusCode = StatusCodes.Status500InternalServerError, Exception? inner = null)
            : base(message, inner)
        {
            StatusCode = statusCode;
        }
    }

    /// <summary>
    /// Minimal OpenAI-compatible chat client. Reads the same configuration keys as
    /// the reference app: LLM_API_KEY, LLM_BASE_URL, LLM_BASE_MODEL and
    /// TAVILY_API_KEY. Retries transient upstream failures with backoff.
    /// </summary>
    public class LlmService
    {
        public const string HttpClientName = "llm";

        private static readonly HashSet<int> RetryableStatus = new() { 429, 500, 502, 503, 504 };
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IConfiguration _configuration;

        public LlmService(IHttpClientFactory httpClientFactory, IConfiguration configuration)
        {
            _httpClientFactory = httpClientFactory;
            _configuration = configuration;
        }

        private string Get(string key) => _configuration[key] ?? string.Empty;

        public string ApiKey => Get("LLM_API_KEY");

        public string BaseUrl
        {
            get
            {
                var value = Get("LLM_BASE_URL");
                return (string.IsNullOrWhiteSpace(value) ? "https://openrouter.ai/api/v1" : value).TrimEnd('/');
            }
        }

        public string Model => Get("LLM_BASE_MODEL");

        public string TavilyKey => Get("TAVILY_API_KEY");

        public bool Configured =>
            !string.IsNullOrWhiteSpace(ApiKey) &&
            !string.IsNullOrWhiteSpace(BaseUrl) &&
            !string.IsNullOrWhiteSpace(Model);

        /// <summary>
        /// NVIDIA NIM reasoning models (e.g. minimax) think before answering,
        /// which is several times slower and can exceed the request timeout.
        /// LLM_DISABLE_THINKING overrides the default, which disables it for NIM.
        /// </summary>
        public bool DisableThinking
        {
            get
            {
                var configured = Get("LLM_DISABLE_THINKING");
                if (!string.IsNullOrWhiteSpace(configured) && bool.TryParse(configured, out var value))
                    return value;
                return BaseUrl.Contains("nvidia", StringComparison.OrdinalIgnoreCase);
            }
        }

        public void AssertConfigured()
        {
            if (!Configured)
                throw new AiException(
                    "LLM API configuration is missing (LLM_API_KEY, LLM_BASE_URL, LLM_BASE_MODEL).");
        }

        public async Task<string> ChatAsync(
            IReadOnlyList<ChatMessage> messages,
            double temperature = 0.7,
            int maxAttempts = 3,
            CancellationToken cancellationToken = default,
            int timeoutSeconds = 90)
        {
            AssertConfigured();

            var client = _httpClientFactory.CreateClient(HttpClientName);
            var payload = new Dictionary<string, object?>
            {
                ["model"] = Model,
                ["messages"] = messages.Select(m => new { role = m.Role, content = m.Content }).ToArray(),
                ["temperature"] = temperature
            };
            if (DisableThinking)
                payload["chat_template_kwargs"] = new Dictionary<string, object?> { ["thinking"] = false };
            var json = JsonSerializer.Serialize(payload, JsonOptions);

            AiException? lastError = null;
            for (var attempt = 0; attempt < maxAttempts; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/chat/completions")
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
                request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {ApiKey}");
                request.Headers.TryAddWithoutValidation("HTTP-Referer", "http://localhost:5099");
                request.Headers.TryAddWithoutValidation("X-Title", "aspnet-postgres-ai");

                HttpResponseMessage response;
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
                    response = await client.SendAsync(request, timeout.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    lastError = new AiException("LLM request timed out.", StatusCodes.Status503ServiceUnavailable);
                    if (attempt < maxAttempts - 1)
                    {
                        await Task.Delay((int)Math.Pow(2, attempt + 1) * 1000, cancellationToken);
                        continue;
                    }
                    throw lastError;
                }
                catch (HttpRequestException ex)
                {
                    lastError = new AiException($"LLM request failed: {ex.Message}", StatusCodes.Status503ServiceUnavailable, ex);
                    if (attempt < maxAttempts - 1)
                    {
                        await Task.Delay((int)Math.Pow(2, attempt + 1) * 1000, cancellationToken);
                        continue;
                    }
                    throw lastError;
                }

                using (response)
                {
                    var body = await response.Content.ReadAsStringAsync(cancellationToken);

                    if (response.IsSuccessStatusCode)
                    {
                        using var document = JsonDocument.Parse(body);
                        if (document.RootElement.TryGetProperty("choices", out var choices) &&
                            choices.ValueKind == JsonValueKind.Array &&
                            choices.GetArrayLength() > 0 &&
                            choices[0].TryGetProperty("message", out var message) &&
                            message.TryGetProperty("content", out var content) &&
                            content.ValueKind == JsonValueKind.String)
                        {
                            var text = content.GetString();
                            if (!string.IsNullOrWhiteSpace(text))
                                return text!;
                        }

                        throw new AiException("LLM response did not contain any content.");
                    }

                    var status = (int)response.StatusCode;
                    var detail = $"LLM API error (HTTP {status}).";
                    try
                    {
                        using var document = JsonDocument.Parse(body);
                        if (document.RootElement.TryGetProperty("error", out var error) &&
                            error.TryGetProperty("message", out var upstream) &&
                            upstream.ValueKind == JsonValueKind.String)
                        {
                            detail = $"LLM API error (HTTP {status}): {upstream.GetString()}";
                        }
                    }
                    catch (JsonException)
                    {
                        // Keep the default detail when the error body is not JSON.
                    }

                    lastError = new AiException(detail, status);
                    if (RetryableStatus.Contains(status) && attempt < maxAttempts - 1)
                    {
                        await Task.Delay((int)Math.Pow(2, attempt + 1) * 1000, cancellationToken);
                        continue;
                    }
                    throw lastError;
                }
            }

            throw lastError ?? new AiException("LLM request failed.");
        }
    }
}
