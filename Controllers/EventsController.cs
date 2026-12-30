using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using aspnet_postgres_ai.Models;
using aspnet_postgres_ai.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace aspnet_postgres_ai.Controllers
{
    [Route("api/events")]
    [ApiController]
    [Authorize]
    public class EventsController : ControllerBase
    {
        private const int HeartbeatSeconds = 15;
        private static readonly TimeSpan EventOffset = TimeSpan.FromHours(2);
        private static readonly JsonSerializerOptions SseJson = new(JsonSerializerDefaults.Web)
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        private readonly DZServiceDBContext _context;
        private readonly EventsBroadcaster _broadcaster;

        public EventsController(DZServiceDBContext context, EventsBroadcaster broadcaster)
        {
            _context = context;
            _broadcaster = broadcaster;
        }

        [HttpGet]
        public async Task<ActionResult<IEnumerable<EventDto>>> Get()
        {
            var latest = await GetLatestAsync(HttpContext.RequestAborted);
            return Ok(latest);
        }

        /// <summary>
        /// Live event stream as Server-Sent Events. Sends a <c>snapshot</c> on
        /// connect and an <c>event</c> frame whenever an event actually changes,
        /// so clients do not need to poll <c>GET /api/events</c>.
        /// </summary>
        [HttpGet("stream")]
        public async Task<IActionResult> Stream(CancellationToken cancellationToken)
        {
            Response.StatusCode = StatusCodes.Status200OK;
            Response.ContentType = "text/event-stream; charset=utf-8";
            Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
            Response.Headers.Connection = "keep-alive";
            Response.Headers["X-Accel-Buffering"] = "no";
            HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

            // Subscribe before reading the snapshot so changes made while the
            // snapshot query runs are not missed.
            using var subscription = _broadcaster.Subscribe();

            try
            {
                var latest = await GetLatestAsync(cancellationToken);
                await WriteSseAsync("snapshot", new { events = latest }, cancellationToken);

                while (!cancellationToken.IsCancellationRequested)
                {
                    var waitRead = subscription.Reader.WaitToReadAsync(cancellationToken).AsTask();
                    var heartbeat = Task.Delay(TimeSpan.FromSeconds(HeartbeatSeconds), cancellationToken);
                    var completed = await Task.WhenAny(waitRead, heartbeat);

                    if (completed == waitRead)
                    {
                        if (!await waitRead)
                        {
                            break;
                        }

                        while (subscription.Reader.TryRead(out var evt))
                        {
                            await WriteSseAsync("event", evt, cancellationToken);
                        }
                    }
                    else
                    {
                        await WriteSseAsync("ping", new
                        {
                            ts = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                        }, cancellationToken);
                    }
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

        [HttpPost]
        public async Task<ActionResult<EventDto>> Post([FromBody] EventInDto dto)
        {
            var deviceId = dto.DeviceId.Trim();
            var eventTime = NormalizeTime(dto.EventTime);

            var existing = await _context.Events
                .Where(e => e.DeviceId == deviceId)
                .OrderByDescending(e => e.Id)
                .FirstOrDefaultAsync();

            var changed = existing is null ||
                existing.DeviceName != dto.DeviceName.Trim() ||
                existing.Status != dto.Status.Trim() ||
                existing.Type != dto.Type.Trim() ||
                existing.EventTime != eventTime;

            if (existing == null)
            {
                existing = new DeviceEvent
                {
                    DeviceId = deviceId,
                    CreatedDate = DateTime.UtcNow
                };
                _context.Events.Add(existing);
                changed = true;
            }

            existing.DeviceName = dto.DeviceName.Trim();
            existing.Status = dto.Status.Trim();
            existing.Type = dto.Type.Trim();
            existing.EventTime = eventTime;

            var device = await _context.Devices.FirstOrDefaultAsync(d => d.Code == deviceId);
            if (device != null)
            {
                if (device.Status != existing.Status)
                {
                    changed = true;
                }
                device.Status = existing.Status;
                if (DateTime.TryParse(eventTime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                {
                    device.UpdatedDate = parsed;
                }
            }

            await _context.SaveChangesAsync();

            var result = new EventDto
            {
                DeviceId = existing.DeviceId,
                DeviceName = existing.DeviceName,
                Status = existing.Status,
                Type = existing.Type,
                EventTime = existing.EventTime
            };

            // Only notify listeners when something actually changed.
            if (changed)
            {
                _broadcaster.Publish(result);
            }

            return Ok(result);
        }

        private async Task<List<EventDto>> GetLatestAsync(CancellationToken cancellationToken)
        {
            var events = await _context.Events.AsNoTracking().ToListAsync(cancellationToken);

            return events
                .GroupBy(e => e.DeviceId)
                .Select(g => g.OrderByDescending(e => e.Id).First())
                .OrderByDescending(e => e.EventTime)
                .Select(e => new EventDto
                {
                    DeviceId = e.DeviceId,
                    DeviceName = e.DeviceName,
                    Status = e.Status,
                    Type = e.Type,
                    EventTime = e.EventTime
                })
                .ToList();
        }

        private async Task WriteSseAsync(string eventName, object payload, CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(payload, SseJson);
            var frame = $"event: {eventName}\ndata: {json}\n\n";
            await Response.WriteAsync(frame, cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
        }

        private static string NormalizeTime(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                // Timestamps with an explicit offset/UTC marker are converted to
                // UTC+2; naive timestamps keep their wall-clock value (matching
                // FastAPI's normalize_time).
                if (HasExplicitOffset(value))
                {
                    if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var offsetParsed))
                        return offsetParsed.ToOffset(EventOffset).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                }
                else if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                {
                    return parsed.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                }
            }

            return DateTimeOffset.UtcNow.ToOffset(EventOffset).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        private static bool HasExplicitOffset(string value)
        {
            if (value.EndsWith('Z') || value.EndsWith('z'))
                return true;

            var timeSeparator = value.IndexOf('T');
            if (timeSeparator < 0)
                timeSeparator = value.IndexOf(' ');
            if (timeSeparator < 0)
                return false;

            for (var i = timeSeparator + 1; i < value.Length; i++)
            {
                if (value[i] == '+' || value[i] == '-')
                    return true;
            }
            return false;
        }
    }
}
