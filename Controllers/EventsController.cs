using System.Globalization;
using aspnet_postgres_ai.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace aspnet_postgres_ai.Controllers
{
    [Route("api/events")]
    [ApiController]
    [Authorize]
    public class EventsController : ControllerBase
    {
        private static readonly TimeSpan EventOffset = TimeSpan.FromHours(2);
        private readonly DZServiceDBContext _context;

        public EventsController(DZServiceDBContext context)
        {
            _context = context;
        }

        [HttpGet]
        public async Task<ActionResult<IEnumerable<EventDto>>> Get()
        {
            var events = await _context.Events.AsNoTracking().ToListAsync();

            var latest = events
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

            return Ok(latest);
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

            if (existing == null)
            {
                existing = new DeviceEvent
                {
                    DeviceId = deviceId,
                    CreatedDate = DateTime.UtcNow
                };
                _context.Events.Add(existing);
            }

            existing.DeviceName = dto.DeviceName.Trim();
            existing.Status = dto.Status.Trim();
            existing.Type = dto.Type.Trim();
            existing.EventTime = eventTime;

            var device = await _context.Devices.FirstOrDefaultAsync(d => d.Code == deviceId);
            if (device != null)
            {
                device.Status = existing.Status;
                if (DateTime.TryParse(eventTime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                    device.UpdatedDate = parsed;
            }

            await _context.SaveChangesAsync();

            return Ok(new EventDto
            {
                DeviceId = existing.DeviceId,
                DeviceName = existing.DeviceName,
                Status = existing.Status,
                Type = existing.Type,
                EventTime = existing.EventTime
            });
        }

        private static string NormalizeTime(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return DateTimeOffset.UtcNow.ToOffset(EventOffset).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

            if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                return parsed.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

            return DateTimeOffset.UtcNow.ToOffset(EventOffset).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
    }
}
