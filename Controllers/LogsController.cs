using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using aspnet_postgres_ai.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

namespace aspnet_postgres_ai.Controllers
{
    /// <summary>
    /// Read-only access to the dated log files under <c>logs/</c>:
    /// <list type="bullet">
    /// <item><c>GET /api/logs/files</c> - log files on disk (newest first)</item>
    /// <item><c>GET /api/logs/tail</c> - last N lines of one file (JSON)</item>
    /// <item><c>GET /api/logs/stream</c> - Server-Sent Events live tail</item>
    /// </list>
    /// </summary>
    [Route("api/logs")]
    [ApiController]
    [Authorize]
    public class LogsController : ControllerBase
    {
        private const int PollIntervalMs = 500;
        private const int HeartbeatSeconds = 15;

        private static readonly JsonSerializerOptions SseJson = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        private readonly LogFileStore _store;

        public LogsController(LogFileStore store)
        {
            _store = store;
        }

        [HttpGet("files")]
        public IActionResult ListFiles()
        {
            var current = _store.CurrentLogName();
            var files = new List<object>();
            if (Directory.Exists(_store.LogDirectory))
            {
                var paths = Directory
                    .EnumerateFiles(_store.LogDirectory, "*.log")
                    .OrderByDescending(p => Path.GetFileName(p), StringComparer.Ordinal);
                foreach (var path in paths)
                {
                    var name = Path.GetFileName(path);
                    if (!LogFileStore.IsValidLogName(name))
                    {
                        continue;
                    }

                    var info = new FileInfo(path);
                    files.Add(new
                    {
                        name,
                        size = info.Length,
                        modified = info.LastWriteTime.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                        current = name == current,
                    });
                }
            }

            return Ok(new { current, files });
        }

        [HttpGet("tail")]
        public IActionResult Tail([FromQuery] string? file, [FromQuery] int lines = 200)
        {
            if (lines < 0 || lines > 5000)
            {
                return BadRequest(new { detail = "lines must be between 0 and 5000" });
            }

            string path;
            try
            {
                path = _store.ResolveLogPath(file);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { detail = ex.Message });
            }

            var exists = System.IO.File.Exists(path);
            var content = exists ? LogFileStore.TailLines(path, lines) : new List<string>();
            var size = exists ? new FileInfo(path).Length : 0;
            return Ok(new
            {
                file = Path.GetFileName(path),
                exists,
                size,
                lines = content,
            });
        }

        [HttpGet("stream")]
        public async Task<IActionResult> Stream(
            [FromQuery] string? file,
            [FromQuery] int lines = 200,
            CancellationToken cancellationToken = default)
        {
            if (lines < 0 || lines > 5000)
            {
                return BadRequest(new { detail = "lines must be between 0 and 5000" });
            }

            string path;
            try
            {
                path = _store.ResolveLogPath(file);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { detail = ex.Message });
            }

            var currentName = _store.CurrentLogName();
            var followCurrent = string.Equals(Path.GetFileName(path), currentName, StringComparison.Ordinal);

            Response.StatusCode = StatusCodes.Status200OK;
            Response.ContentType = "text/event-stream; charset=utf-8";
            Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
            Response.Headers.Connection = "keep-alive";
            Response.Headers["X-Accel-Buffering"] = "no";
            HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

            try
            {
                var exists = System.IO.File.Exists(path);
                // Capture the offset BEFORE reading the snapshot so lines appended
                // while the snapshot is being read are picked up by the loop below.
                var offset = exists ? new FileInfo(path).Length : 0;
                var snapshot = exists ? LogFileStore.TailLines(path, lines) : new List<string>();
                await WriteSseAsync("init", new
                {
                    file = Path.GetFileName(path),
                    exists,
                    lines = snapshot,
                }, cancellationToken);

                var buffer = string.Empty;
                var ticks = 0;
                var heartbeatEvery = Math.Max(1, HeartbeatSeconds * 1000 / PollIntervalMs);
                var decoder = Encoding.UTF8.GetDecoder();

                while (!cancellationToken.IsCancellationRequested)
                {
                    // Midnight rollover: the logger switches to a new dated file.
                    if (followCurrent)
                    {
                        var nextName = _store.CurrentLogName();
                        if (!string.Equals(Path.GetFileName(path), nextName, StringComparison.Ordinal))
                        {
                            path = Path.Combine(_store.LogDirectory, nextName);
                            offset = 0;
                            buffer = string.Empty;
                            decoder.Reset();
                            await WriteSseAsync("rotate", new { file = nextName }, cancellationToken);
                        }
                    }

                    if (System.IO.File.Exists(path))
                    {
                        long size;
                        try
                        {
                            size = new FileInfo(path).Length;
                        }
                        catch (IOException)
                        {
                            size = offset;
                        }

                        if (size < offset)
                        {
                            // File truncated or replaced.
                            offset = 0;
                            buffer = string.Empty;
                            decoder.Reset();
                            await WriteSseAsync("reset", new { file = Path.GetFileName(path) }, cancellationToken);
                        }

                        if (size > offset)
                        {
                            var advanced = false;
                            try
                            {
                                using var stream = new FileStream(
                                    path,
                                    FileMode.Open,
                                    FileAccess.Read,
                                    FileShare.ReadWrite | FileShare.Delete);
                                stream.Seek(offset, SeekOrigin.Begin);
                                var toRead = (int)Math.Min(size - offset, 1024 * 1024);
                                var chunk = new byte[toRead];
                                var total = 0;
                                while (total < toRead)
                                {
                                    var n = await stream.ReadAsync(chunk.AsMemory(total, toRead - total), cancellationToken);
                                    if (n == 0)
                                    {
                                        break;
                                    }
                                    total += n;
                                }

                                offset += total;
                                var chars = new char[decoder.GetCharCount(chunk, 0, total)];
                                decoder.GetChars(chunk, 0, total, chars, 0);
                                buffer += new string(chars);

                                var parts = buffer.Split('\n');
                                if (parts.Length > 1)
                                {
                                    var completed = parts[..^1]
                                        .Select(line => line.EndsWith('\r') ? line[..^1] : line)
                                        .ToList();
                                    buffer = parts[^1];
                                    ticks = 0;
                                    await WriteSseAsync("lines", new
                                    {
                                        file = Path.GetFileName(path),
                                        lines = completed,
                                    }, cancellationToken);
                                    advanced = true;
                                }
                            }
                            catch (IOException)
                            {
                                // File was rotated/deleted between stat and read; retry next poll.
                            }
                            catch (UnauthorizedAccessException)
                            {
                                // Same as above.
                            }

                            if (advanced)
                            {
                                continue;
                            }
                        }
                    }

                    ticks++;
                    if (ticks >= heartbeatEvery)
                    {
                        ticks = 0;
                        await WriteSseAsync("ping", new
                        {
                            ts = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                        }, cancellationToken);
                    }

                    await Task.Delay(PollIntervalMs, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                // Client disconnected.
            }
            catch (IOException)
            {
                // Client disconnected while the response was being written.
            }

            return new EmptyResult();
        }

        private async Task WriteSseAsync(string eventName, object payload, CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(payload, SseJson);
            var frame = $"event: {eventName}\ndata: {json}\n\n";
            await Response.WriteAsync(frame, cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
        }
    }
}
