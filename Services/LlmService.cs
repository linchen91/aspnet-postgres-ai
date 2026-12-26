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

        public bool IsOpenRouter => BaseUrl.Contains("openrouter.ai", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Output token cap sent with every request. Without it OpenRouter reserves
        /// the model's full context (e.g. 131k tokens) against the account balance
        /// and rejects low-credit calls with HTTP 402; it also bounds generation time.
        /// </summary>
        public int MaxTokens
        {
            get
            {
                var configured = Get("LLM_MAX_TOKENS");
                return int.TryParse(configured, out var value) && value > 0 ? value : 4096;
            }
        }

        /// <summary>
        /// Reasoning models (e.g. NVIDIA NIM minimax, OpenRouter free Nemotron/GLM)
        /// think before answering. That is several times slower and can consume the
        /// entire output budget, leaving an empty content string. LLM_DISABLE_THINKING
        /// overrides the default, which disables reasoning for NIM and OpenRouter.
        /// </summary>
        public bool DisableThinking
        {
            get
            {
                var configured = Get("LLM_DISABLE_THINKING");
                if (!string.IsNullOrWhiteSpace(configured) && bool.TryParse(configured, out var value))
                    return value;
                return BaseUrl.Contains("nvidia", StringComparison.OrdinalIgnoreCase) || IsOpenRouter;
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
                ["temperature"] = temperature,
                ["max_tokens"] = MaxTokens
            };
            if (DisableThinking)
            {
                if (IsOpenRouter)
                {
                    // OpenRouter's unified reasoning switch; chat_template_kwargs is not
                    // supported by the router, so reasoning models would ignore it.
                    payload["reasoning"] = new Dictionary<string, object?> { ["enabled"] = false };
                }
                else
                {
                    payload["chat_template_kwargs"] = new Dictionary<string, object?> { ["thinking"] = false };
                }
            }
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
                        string? text = null;
                        string? finishReason = null;
                        string? model = null;
                        int? reasoningTokens = null;

                        try
                        {
                            using var document = JsonDocument.Parse(body);
                            var root = document.RootElement;
                            if (root.TryGetProperty("model", out var modelElement) &&
                                modelElement.ValueKind == JsonValueKind.String)
                            {
                                model = modelElement.GetString();
                            }
                            if (root.TryGetProperty("usage", out var usage) &&
                                usage.ValueKind == JsonValueKind.Object &&
                                usage.TryGetProperty("completion_tokens_details", out var details) &&
                                details.ValueKind == JsonValueKind.Object &&
                                details.TryGetProperty("reasoning_tokens", out var reasoning) &&
                                reasoning.TryGetInt32(out var reasoningCount))
                            {
                                reasoningTokens = reasoningCount;
                            }
                            if (root.TryGetProperty("choices", out var choices) &&
                                choices.ValueKind == JsonValueKind.Array &&
                                choices.GetArrayLength() > 0)
                            {
                                var first = choices[0];
                                if (first.TryGetProperty("finish_reason", out var finish) &&
                                    finish.ValueKind == JsonValueKind.String)
                                {
                                    finishReason = finish.GetString();
                                }
                                if (first.TryGetProperty("message", out var message))
                                    text = ExtractContent(message);
                            }
                        }
                        catch (JsonException ex)
                        {
                            lastError = new AiException(
                                "LLM response was not valid JSON.", StatusCodes.Status502BadGateway, ex);
                            if (attempt < maxAttempts - 1)
                            {
                                await Task.Delay((int)Math.Pow(2, attempt + 1) * 1000, cancellationToken);
                                continue;
                            }
                            throw lastError;
                        }

                        if (!string.IsNullOrWhiteSpace(text))
                            return text!;

                        var summary = $"finish_reason={finishReason ?? "unknown"}";
                        if (!string.IsNullOrEmpty(model)) summary += $", model={model}";
                        if (!string.IsNullOrEmpty(Model) && !string.Equals(model, Model, StringComparison.OrdinalIgnoreCase))
                            summary += $", requested_model={Model}";
                        if (reasoningTokens is > 0) summary += $", reasoning_tokens={reasoningTokens}";
                        var hint = string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase)
                            ? " The model exhausted its output budget before answering; disable thinking or raise LLM_MAX_TOKENS."
                            : string.Empty;

                        lastError = new AiException(
                            $"LLM response did not contain any content ({summary}).{hint}",
                            StatusCodes.Status502BadGateway);
                        if (attempt < maxAttempts - 1)
                        {
                            await Task.Delay((int)Math.Pow(2, attempt + 1) * 1000, cancellationToken);
                            continue;
                        }
                        throw lastError;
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

        /// <summary>
        /// Extracts assistant text from a choice message. Most providers return a
        /// plain string; some return an array of content parts.
        /// </summary>
        private static string? ExtractContent(JsonElement message)
        {
            if (message.ValueKind != JsonValueKind.Object ||
                !message.TryGetProperty("content", out var content))
            {
                return null;
            }

            if (content.ValueKind == JsonValueKind.String)
                return content.GetString();

            if (content.ValueKind == JsonValueKind.Array)
            {
                var builder = new StringBuilder();
                foreach (var part in content.EnumerateArray())
                {
                    if (part.ValueKind == JsonValueKind.String)
                    {
                        builder.Append(part.GetString());
                    }
                    else if (part.ValueKind == JsonValueKind.Object &&
                             part.TryGetProperty("text", out var text) &&
                             text.ValueKind == JsonValueKind.String)
                    {
                        builder.Append(text.GetString());
                    }
                }
                return builder.ToString();
            }

            return null;
        }
    }
}
