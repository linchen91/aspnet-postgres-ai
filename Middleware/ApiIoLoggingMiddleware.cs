using System.Diagnostics;
using System.Text;
using aspnet_postgres_ai.Services;

namespace aspnet_postgres_ai.Middleware
{
    /// <summary>
    /// Logs one API I/O line per HTTP request (method, path, status, duration and
    /// textual request/response bodies) through the <c>api-io</c> logger category,
    /// mirroring the Python reference app's middleware so the Logs page can parse
    /// and display the lines.
    /// </summary>
    public sealed class ApiIoLoggingMiddleware
    {
        private const int MaxCapturedChars = 512 * 1024;
        private const int MaxCapturedBytes = 512 * 1024;

        private readonly RequestDelegate _next;
        private readonly ILogger _logger;

        public ApiIoLoggingMiddleware(RequestDelegate next, ILoggerFactory loggerFactory)
        {
            _next = next;
            _logger = loggerFactory.CreateLogger("api-io");
        }

        public async Task InvokeAsync(HttpContext context)
        {
            var path = context.Request.Path.Value ?? string.Empty;
            if (HttpMethods.IsOptions(context.Request.Method) || ShouldSkip(path))
            {
                await _next(context);
                return;
            }

            var started = Stopwatch.GetTimestamp();
            var reqContentType = (context.Request.ContentType ?? string.Empty).ToLowerInvariant();
            var reqLog = await ReadRequestBodyAsync(context, reqContentType);

            var originalBody = context.Response.Body;
            var capture = new ResponseCaptureStream(
                originalBody,
                () => IsTextual(context.Response.ContentType),
                MaxCapturedBytes);
            context.Response.Body = capture;

            try
            {
                await _next(context);
            }
            finally
            {
                context.Response.Body = originalBody;
            }

            var respContentType = (context.Response.ContentType ?? string.Empty).ToLowerInvariant();
            // Do not log HTML documents (matches the Python middleware's skip_html).
            if (respContentType.Contains("text/html", StringComparison.Ordinal))
            {
                return;
            }

            var respLog = capture.IsTextual
                ? capture.GetText()
                : $"<{capture.TotalBytes} bytes binary>";
            var elapsedMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var line =
                $"{context.Request.Method} {path} - {context.Response.StatusCode} ({elapsedMs} ms) | " +
                $"reqCT={reqContentType} | respCT={respContentType} | req={reqLog} | resp={respLog}";

            _logger.Log(
                LogLevel.Information,
                new EventId(0),
                line,
                null,
                static (state, _) => state);
        }

        private static bool ShouldSkip(string path) =>
            path.StartsWith("/api/logs/stream", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/events/stream", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/events/ws", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, "/metrics", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/swagger", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/openapi", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, "/favicon.ico", StringComparison.OrdinalIgnoreCase);

        private static bool IsTextual(string? contentType)
        {
            var value = (contentType ?? string.Empty).ToLowerInvariant();
            return value.Contains("application/json", StringComparison.Ordinal) ||
                   value.StartsWith("text/", StringComparison.Ordinal) ||
                   value.Contains("+json", StringComparison.Ordinal);
        }

        private static async Task<string> ReadRequestBodyAsync(HttpContext context, string reqContentType)
        {
            var length = context.Request.ContentLength;
            if (!IsTextual(reqContentType))
            {
                return length is > 0 ? $"<{length} bytes binary>" : string.Empty;
            }

            if (length == 0)
            {
                return string.Empty;
            }

            try
            {
                context.Request.EnableBuffering();
                using var reader = new StreamReader(
                    context.Request.Body,
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: false,
                    bufferSize: 4096,
                    leaveOpen: true);
                var builder = new StringBuilder();
                var buffer = new char[8192];
                while (builder.Length < MaxCapturedChars)
                {
                    var toRead = Math.Min(buffer.Length, MaxCapturedChars - builder.Length);
                    var read = await reader.ReadAsync(buffer.AsMemory(0, toRead));
                    if (read == 0)
                    {
                        break;
                    }
                    builder.Append(buffer, 0, read);
                }
                context.Request.Body.Position = 0;
                return builder.ToString();
            }
            catch (Exception)
            {
                if (context.Request.Body.CanSeek)
                {
                    context.Request.Body.Position = 0;
                }
                return "<unreadable request body>";
            }
        }

        /// <summary>
        /// Forwards all writes to the real response stream while keeping a capped
        /// copy of textual bodies for logging.
        /// </summary>
        private sealed class ResponseCaptureStream : Stream
        {
            private readonly Stream _inner;
            private readonly Func<bool> _isTextual;
            private readonly int _maxBytes;
            private readonly MemoryStream _capture = new();
            private bool? _textual;

            public ResponseCaptureStream(Stream inner, Func<bool> isTextual, int maxBytes)
            {
                _inner = inner;
                _isTextual = isTextual;
                _maxBytes = maxBytes;
            }

            public long TotalBytes { get; private set; }

            public bool IsTextual => _textual ?? _isTextual();

            public string GetText()
            {
                var bytes = _capture.GetBuffer();
                var text = Encoding.UTF8.GetString(bytes, 0, (int)_capture.Length);
                return TotalBytes > _capture.Length ? text + "<truncated>" : text;
            }

            private void DetermineTextual()
            {
                _textual ??= _isTextual();
            }

            private void Capture(ReadOnlySpan<byte> buffer)
            {
                TotalBytes += buffer.Length;
                DetermineTextual();
                if (_textual != true || _capture.Length >= _maxBytes)
                {
                    return;
                }

                var remaining = (int)Math.Min(_maxBytes - _capture.Length, buffer.Length);
                _capture.Write(buffer[..remaining]);
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                Capture(buffer.AsSpan(offset, count));
                _inner.Write(buffer, offset, count);
            }

            public override void Write(ReadOnlySpan<byte> buffer)
            {
                Capture(buffer);
                _inner.Write(buffer);
            }

            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                Capture(buffer.AsSpan(offset, count));
                return _inner.WriteAsync(buffer, offset, count, cancellationToken);
            }

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                Capture(buffer.Span);
                return _inner.WriteAsync(buffer, cancellationToken);
            }

            public override void Flush() => _inner.Flush();

            public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }
    }
}
