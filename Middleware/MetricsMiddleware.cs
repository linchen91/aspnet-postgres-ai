using System.Diagnostics;
using aspnet_postgres_ai.Services;

namespace aspnet_postgres_ai.Middleware
{
    /// <summary>
    /// Records Prometheus HTTP metrics using route templates as labels, mirroring
    /// the Python reference app's <c>MetricsMiddleware</c>. <c>/metrics</c>
    /// scrapes and WebSocket connections are not counted.
    /// </summary>
    public sealed class MetricsMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly MetricsService _metrics;

        public MetricsMiddleware(RequestDelegate next, MetricsService metrics)
        {
            _next = next;
            _metrics = metrics;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            var path = context.Request.Path.Value ?? string.Empty;
            if (string.Equals(path, "/metrics", StringComparison.OrdinalIgnoreCase) ||
                context.WebSockets.IsWebSocketRequest)
            {
                await _next(context);
                return;
            }

            var method = context.Request.Method;
            _metrics.RequestStarted();
            var started = Stopwatch.GetTimestamp();
            var status = 500;

            try
            {
                await _next(context);
                status = context.Response.StatusCode;
            }
            finally
            {
                if (status == 500 && context.Response.HasStarted)
                {
                    status = context.Response.StatusCode;
                }
                var routeLabel = ResolveRouteLabel(context, path);
                var elapsed = Stopwatch.GetElapsedTime(started);
                _metrics.Observe(method, routeLabel, status, elapsed);
            }
        }

        private static string ResolveRouteLabel(HttpContext context, string path)
        {
            if (context.GetEndpoint() is RouteEndpoint routeEndpoint)
            {
                var raw = routeEndpoint.RoutePattern.RawText;
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    var label = raw.StartsWith('/') ? raw : "/" + raw;
                    // Normalize [controller] substitutions (e.g. /api/Auth/token)
                    // to the lowercase URL form used by the Python reference app.
                    return label.ToLowerInvariant();
                }
            }

            return path.StartsWith("/static/", StringComparison.OrdinalIgnoreCase)
                ? "static"
                : "other";
        }
    }
}
