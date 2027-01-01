using System.Globalization;
using aspnet_postgres_ai.Models;
using Microsoft.EntityFrameworkCore;

namespace aspnet_postgres_ai.Services
{
    /// <summary>
    /// Shared event persistence and broadcasting used by the REST controller,
    /// the WebSocket endpoint and the gRPC EventService. Latest events are read
    /// from the shared PostgreSQL <c>events</c> table and changes are pushed to
    /// all subscribers through <see cref="EventsBroadcaster"/>.
    /// </summary>
    public sealed class EventsService
    {
        private static readonly TimeSpan EventOffset = TimeSpan.FromHours(2);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly EventsBroadcaster _broadcaster;

        public EventsService(IServiceScopeFactory scopeFactory, EventsBroadcaster broadcaster)
        {
            _scopeFactory = scopeFactory;
            _broadcaster = broadcaster;
        }

        public EventsBroadcaster Broadcaster => _broadcaster;

        public async Task<List<EventDto>> GetLatestAsync(CancellationToken cancellationToken)
        {
            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<DZServiceDBContext>();

            var events = await context.Events.AsNoTracking().ToListAsync(cancellationToken);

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

        public async Task<EventDto> PublishAsync(EventInDto dto, CancellationToken cancellationToken)
        {
            var deviceId = (dto.DeviceId ?? string.Empty).Trim();
            var deviceName = (dto.DeviceName ?? string.Empty).Trim();
            var statusValue = (dto.Status ?? string.Empty).Trim();
            var typeValue = (dto.Type ?? string.Empty).Trim();
            var eventTime = NormalizeTime(dto.EventTime);

            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<DZServiceDBContext>();

            var existing = await context.Events
                .Where(e => e.DeviceId == deviceId)
                .OrderByDescending(e => e.Id)
                .FirstOrDefaultAsync(cancellationToken);

            var changed = existing is null ||
                existing.DeviceName != deviceName ||
                existing.Status != statusValue ||
                existing.Type != typeValue ||
                existing.EventTime != eventTime;

            if (existing == null)
            {
                existing = new DeviceEvent
                {
                    DeviceId = deviceId,
                    CreatedDate = DateTime.UtcNow
                };
                context.Events.Add(existing);
                changed = true;
            }

            existing.DeviceName = deviceName;
            existing.Status = statusValue;
            existing.Type = typeValue;
            existing.EventTime = eventTime;

            var device = await context.Devices.FirstOrDefaultAsync(d => d.Code == deviceId, cancellationToken);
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

            await context.SaveChangesAsync(cancellationToken);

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

            return result;
        }

        public static string NormalizeTime(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                // Timestamps with an explicit offset/UTC marker are converted to
                // UTC+2; naive timestamps keep their wall-clock value (matching
                // the reference normalize_time).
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

        public static string NowString() =>
            DateTimeOffset.UtcNow.ToOffset(EventOffset).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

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
