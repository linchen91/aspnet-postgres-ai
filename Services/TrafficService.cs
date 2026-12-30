using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace aspnet_postgres_ai.Services
{
    /// <summary>
    /// Port of the reference traffic service: runs the YOLOv8 Python bridge
    /// (ai/traffic_detect.py) against a snapshot URL and returns the detected
    /// vehicle counts plus an annotated JPEG as a data URL.
    /// </summary>
    public class TrafficService
    {
        private const int TimeoutMs = 90_000;

        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        private readonly IConfiguration _configuration;
        private readonly ILogger<TrafficService> _logger;
        private readonly IHostEnvironment _environment;

        public TrafficService(
            IConfiguration configuration,
            ILogger<TrafficService> logger,
            IHostEnvironment environment)
        {
            _configuration = configuration;
            _logger = logger;
            _environment = environment;
        }

        public async Task<Dictionary<string, object?>> DetectAsync(
            string? rawUrl, double? conf, IEnumerable<string>? vehicleClasses, CancellationToken cancellationToken)
        {
            var url = (rawUrl ?? string.Empty).Trim();
            if (url.Length == 0)
                throw new AiException("Missing 'url' in request body.", StatusCodes.Status400BadRequest);

            if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) ||
                (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
            {
                throw new AiException("The provided url is not a valid HTTP URL.", StatusCodes.Status400BadRequest);
            }

            var script = FindScript();
            if (script == null)
                throw new AiException(
                    "Traffic detection failed: YOLO bridge script is missing. Expected ai/traffic_detect.py. " +
                    "Ensure Python, ultralytics, opencv-python and requests are installed, or set PYTHON_PATH and YOLO_MODEL_PATH.",
                    StatusCodes.Status503ServiceUnavailable);

            var python = _configuration["PYTHON_PATH"];
            if (string.IsNullOrWhiteSpace(python)) python = "python";

            var payload = new
            {
                url,
                model = FindModel(),
                conf = conf ?? 0.2,
                vehicle_classes = vehicleClasses?.ToArray()
            };

            string stdout;
            string stderr;
            int exitCode;
            try
            {
                (stdout, stderr, exitCode) = await RunProcessAsync(
                    python,
                    new[] { script, JsonSerializer.Serialize(payload, JsonOptions) },
                    TimeoutMs,
                    cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Traffic detection failed to start");
                throw new AiException(
                    $"Traffic detection failed: {ex.Message}. Ensure Python, ultralytics, opencv-python and requests are installed, or set PYTHON_PATH and YOLO_MODEL_PATH.",
                    StatusCodes.Status503ServiceUnavailable,
                    ex);
            }

            if (exitCode != 0)
            {
                var detail = stderr.Trim();
                _logger.LogWarning("Traffic detection exited with {Code}: {Detail}", exitCode, detail);
                throw new AiException(
                    $"Traffic detection failed: {(detail.Length > 0 ? detail : $"YOLO process exited with code {exitCode}")}. " +
                    "Ensure Python, ultralytics, opencv-python and requests are installed, or set PYTHON_PATH and YOLO_MODEL_PATH.",
                    StatusCodes.Status503ServiceUnavailable);
            }

            try
            {
                using var document = JsonDocument.Parse(stdout.Trim());
                var root = document.RootElement;

                var vehicles = 0;
                if (root.TryGetProperty("vehicles", out var count) && count.ValueKind == JsonValueKind.Number)
                    count.TryGetInt32(out vehicles);

                var byClass = new Dictionary<string, int>();
                if (root.TryGetProperty("by_class", out var classes) && classes.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in classes.EnumerateObject())
                    {
                        if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var value))
                            byClass[property.Name] = value;
                    }
                }

                var image = string.Empty;
                if (root.TryGetProperty("image_base64", out var imageElement) && imageElement.ValueKind == JsonValueKind.String)
                    image = imageElement.GetString() ?? string.Empty;

                return new Dictionary<string, object?>
                {
                    ["vehicles"] = vehicles,
                    ["by_class"] = byClass,
                    ["image_base64"] = image
                };
            }
            catch (JsonException ex)
            {
                throw new AiException(
                    $"Traffic detection failed: the detection bridge returned an unreadable response ({ex.Message}).",
                    StatusCodes.Status503ServiceUnavailable,
                    ex);
            }
        }

        private string? FindScript()
        {
            var candidates = new[]
            {
                Path.Combine(_environment.ContentRootPath, "ai", "traffic_detect.py"),
                Path.Combine(AppContext.BaseDirectory, "traffic_detect.py"),
                Path.Combine(AppContext.BaseDirectory, "..", "..", "ai", "traffic_detect.py")
            };
            return candidates.Select(Path.GetFullPath).FirstOrDefault(File.Exists);
        }

        private string FindModel()
        {
            var configured = _configuration["YOLO_MODEL_PATH"];
            if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
                return configured;

            var candidates = new[]
            {
                Path.Combine(_environment.ContentRootPath, "yolov8n.pt"),
                Path.Combine(_environment.ContentRootPath, "ai", "yolov8n.pt"),
                Path.Combine(Directory.GetCurrentDirectory(), "yolov8n.pt")
            };
            return candidates.Select(Path.GetFullPath).FirstOrDefault(File.Exists) ?? "yolov8n.pt";
        }

        private static async Task<(string Stdout, string Stderr, int ExitCode)> RunProcessAsync(
            string command, string[] args, int timeoutMs, CancellationToken cancellationToken)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = command,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var argument in args)
                startInfo.ArgumentList.Add(argument);

            using var process = new Process { StartInfo = startInfo };
            if (!process.Start())
                throw new InvalidOperationException($"Could not start '{command}'.");

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(timeoutMs);

            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw new TimeoutException($"Traffic detection timed out after {timeoutMs}ms");
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            return (stdout, stderr, process.ExitCode);
        }
    }
}
