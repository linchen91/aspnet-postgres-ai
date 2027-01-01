using System.Globalization;
using System.Text;

namespace aspnet_postgres_ai.Services
{
    /// <summary>
    /// Minimal Prometheus metrics registry mirroring the Python reference app's
    /// <c>core/metrics.py</c>: request counter, duration histogram and in-progress
    /// gauge, exposed at <c>GET /metrics</c> in the Prometheus text format.
    /// </summary>
    public sealed class MetricsService
    {
        private static readonly double[] Buckets =
        {
            0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60
        };

        private readonly object _gate = new();
        private readonly Dictionary<(string Method, string Route, string Status), long> _requestTotals = new();
        private readonly Dictionary<(string Method, string Route), HistogramState> _durations = new();
        private long _inProgress;

        public void RequestStarted() => Interlocked.Increment(ref _inProgress);

        public void Observe(string method, string route, int status, TimeSpan elapsed)
        {
            var seconds = elapsed.TotalSeconds;
            if (seconds < 0 || double.IsNaN(seconds) || double.IsInfinity(seconds)) seconds = 0;

            lock (_gate)
            {
                var totalKey = (method, route, status.ToString(CultureInfo.InvariantCulture));
                _requestTotals[totalKey] = _requestTotals.GetValueOrDefault(totalKey) + 1;

                var durationKey = (method, route);
                if (!_durations.TryGetValue(durationKey, out var histogram))
                {
                    histogram = new HistogramState();
                    _durations[durationKey] = histogram;
                }
                histogram.Observe(seconds);
            }

            Interlocked.Decrement(ref _inProgress);
        }

        public string Render()
        {
            var builder = new StringBuilder(2048);

            builder.AppendLine("# HELP aspnet_http_requests_total Total HTTP requests handled by the ASP.NET app.");
            builder.AppendLine("# TYPE aspnet_http_requests_total counter");
            lock (_gate)
            {
                foreach (var ((method, route, status), value) in _requestTotals
                             .OrderBy(entry => entry.Key.Method, StringComparer.Ordinal)
                             .ThenBy(entry => entry.Key.Route, StringComparer.Ordinal)
                             .ThenBy(entry => entry.Key.Status, StringComparer.Ordinal))
                {
                    builder.Append("aspnet_http_requests_total{method=\"")
                        .Append(Escape(method))
                        .Append("\",route=\"")
                        .Append(Escape(route))
                        .Append("\",status=\"")
                        .Append(Escape(status))
                        .Append("\"} ")
                        .Append(value.ToString(CultureInfo.InvariantCulture))
                        .Append('\n');
                }
            }

            builder.AppendLine("# HELP aspnet_http_request_duration_seconds HTTP request duration in seconds.");
            builder.AppendLine("# TYPE aspnet_http_request_duration_seconds histogram");
            lock (_gate)
            {
                foreach (var ((method, route), histogram) in _durations
                             .OrderBy(entry => entry.Key.Method, StringComparer.Ordinal)
                             .ThenBy(entry => entry.Key.Route, StringComparer.Ordinal))
                {
                    var labels = $"method=\"{Escape(method)}\",route=\"{Escape(route)}\"";
                    for (var i = 0; i < Buckets.Length; i++)
                    {
                        builder.Append("aspnet_http_request_duration_seconds_bucket{")
                            .Append(labels)
                            .Append(",le=\"")
                            .Append(Buckets[i].ToString("G", CultureInfo.InvariantCulture))
                            .Append("\"} ")
                            .Append(histogram.BucketCounts[i].ToString(CultureInfo.InvariantCulture))
                            .Append('\n');
                    }
                    builder.Append("aspnet_http_request_duration_seconds_bucket{")
                        .Append(labels)
                        .Append(",le=\"+Inf\"} ")
                        .Append(histogram.Count.ToString(CultureInfo.InvariantCulture))
                        .Append('\n');
                    builder.Append("aspnet_http_request_duration_seconds_sum{")
                        .Append(labels)
                        .Append("} ")
                        .Append(FormatDouble(histogram.Sum))
                        .Append('\n');
                    builder.Append("aspnet_http_request_duration_seconds_count{")
                        .Append(labels)
                        .Append("} ")
                        .Append(histogram.Count.ToString(CultureInfo.InvariantCulture))
                        .Append('\n');
                }
            }

            builder.AppendLine("# HELP aspnet_http_requests_in_progress Number of HTTP requests currently being processed.");
            builder.AppendLine("# TYPE aspnet_http_requests_in_progress gauge");
            builder.Append("aspnet_http_requests_in_progress ")
                .Append(Interlocked.Read(ref _inProgress).ToString(CultureInfo.InvariantCulture))
                .Append('\n');

            return builder.ToString();
        }

        private static string Escape(string value) =>
            value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");

        private static string FormatDouble(double value) =>
            value.ToString("0.################", CultureInfo.InvariantCulture);

        private sealed class HistogramState
        {
            public long[] BucketCounts { get; } = new long[Buckets.Length];
            public double Sum { get; set; }
            public long Count { get; set; }

            public void Observe(double seconds)
            {
                Sum += seconds;
                Count++;
                for (var i = 0; i < Buckets.Length; i++)
                {
                    if (seconds <= Buckets[i])
                    {
                        BucketCounts[i]++;
                    }
                }
            }
        }
    }
}
