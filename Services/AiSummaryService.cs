using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace aspnet_postgres_ai.Services
{
    /// <summary>
    /// Port of the reference AI summary: asks the configured LLM for a concise
    /// plain-text fleet summary. When no LLM is configured (or the call fails)
    /// it falls back to a deterministic summary built from the same statistics.
    /// </summary>
    public class AiSummaryService
    {
        private readonly LlmService _llm;
        private readonly ILogger<AiSummaryService> _logger;

        public AiSummaryService(LlmService llm, ILogger<AiSummaryService> logger)
        {
            _llm = llm;
            _logger = logger;
        }

        public async Task<string> SummarizeAsync(JsonElement body, CancellationToken cancellationToken)
        {
            if (body.ValueKind != JsonValueKind.Object ||
                !TryGetProperty(body, "stats", out var stats) ||
                stats.ValueKind != JsonValueKind.Object)
            {
                throw new AiException("Missing 'stats' in request payload.", StatusCodes.Status400BadRequest);
            }

            var total = ReadInt(stats, "deviceCount", "deviceCounts");
            var active = ReadInt(stats, "activeCount");
            var error = ReadInt(stats, "errorCount");
            var offline = ReadInt(stats, "offlineCount");
            var updates = DescribeUpdates(stats);

            var fallback = BuildFallback(total, active, offline, error, updates);
            if (!_llm.Configured)
                return fallback;

            var today = DateTime.UtcNow.ToString("yyyy-MM-dd");
            var messages = new[]
            {
                new ChatMessage(
                    "system",
                    "You are a helpful assistant that summarizes text. " +
                    "You will receive a text input and your task is to provide a concise summary of the content. "),
                new ChatMessage(
                    "user",
                    $"Today is {today}. Here are the device statistics:\n" +
                    $"- Total devices: {total}\n" +
                    $"- Active devices: {active}\n" +
                    $"- Devices with errors: {error}\n" +
                    $"- Offline devices: {offline}\n" +
                    $"Devices that require updates:\n{(updates.Count > 0 ? string.Join("\n", updates) : "No devices require updates.")}\n\n" +
                    "Please provide a concise summary of the above information. " +
                    "Answer in plain text (no Markdown) in at most four sentences.")
            };

            try
            {
                var summary = await _llm.ChatAsync(messages, 0.2, 2, cancellationToken, 60);
                return string.IsNullOrWhiteSpace(summary) ? fallback : summary.Trim();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "LLM summary failed, using deterministic summary");
                return fallback;
            }
        }

        private static List<string> DescribeUpdates(JsonElement stats)
        {
            var updates = new List<string>();
            if (!TryGetProperty(stats, "RecUpdDevices", out var recent) &&
                !TryGetProperty(stats, "recUpdDevices", out recent))
                return updates;

            if (recent.ValueKind != JsonValueKind.Array)
                return updates;

            foreach (var device in recent.EnumerateArray())
            {
                if (device.ValueKind != JsonValueKind.Object)
                    continue;

                var name = ReadString(device, "Name", "name") ?? "_";
                var status = ReadString(device, "Status", "status") ?? "_";
                var updated = ReadString(device, "UpdatedDate", "updatedDate") ?? "_";
                updates.Add($"- {name} status {status} updated Date {updated}");
            }
            return updates;
        }

        private static string BuildFallback(
            int total, int active, int offline, int error, IReadOnlyList<string> updates)
        {
            if (total == 0)
                return "No devices are registered yet. Add devices to see a summary of their state.";

            var builder = new StringBuilder();
            builder.Append($"The fleet contains {total} device(s): {active} active, {offline} offline and {error} reporting errors.");

            if (error > 0)
                builder.Append(" Investigate the devices with errors first.");
            else if (offline > 0)
                builder.Append(" No errors were reported, but some devices are offline.");
            else
                builder.Append(" All registered devices are healthy.");

            if (updates.Count > 0)
            {
                builder.AppendLine();
                builder.AppendLine("Devices requiring updates:");
                builder.Append(string.Join("\n", updates));
            }
            return builder.ToString();
        }

        private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
        {
            if (element.TryGetProperty(name, out value))
                return true;

            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }

            value = default;
            return false;
        }

        private static int ReadInt(JsonElement element, params string[] names)
        {
            foreach (var name in names)
            {
                if (!TryGetProperty(element, name, out var value))
                    continue;

                if (value.ValueKind == JsonValueKind.Number)
                {
                    if (value.TryGetInt32(out var number))
                        return number;

                    if (value.TryGetDouble(out var floating) &&
                        !double.IsNaN(floating) &&
                        !double.IsInfinity(floating) &&
                        floating >= int.MinValue &&
                        floating <= int.MaxValue)
                        return (int)floating;
                }

                if (value.ValueKind == JsonValueKind.String &&
                    int.TryParse(value.GetString(), out var parsed))
                    return parsed;
            }
            return 0;
        }

        private static string? ReadString(JsonElement element, params string[] names)
        {
            foreach (var name in names)
            {
                if (TryGetProperty(element, name, out var value) && value.ValueKind == JsonValueKind.String)
                    return value.GetString();
            }
            return null;
        }
    }
}
