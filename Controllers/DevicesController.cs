using aspnet_postgres_ai.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace aspnet_postgres_ai.Controllers
{
    [Route("api/devices")]
    [ApiController]
    [Authorize]
    public class DevicesController : ControllerBase
    {
        private readonly DZServiceDBContext _context;

        public DevicesController(DZServiceDBContext context)
        {
            _context = context;
        }

        [HttpGet]
        public async Task<ActionResult<IEnumerable<DeviceDto>>> Get([FromQuery] string? userAccount = null)
        {
            var devices = await _context.Devices
                .AsNoTracking()
                .OrderBy(d => d.Id)
                .ToListAsync();

            var account = userAccount?.Trim();
            if (!string.IsNullOrWhiteSpace(account))
            {
                var roleId = await _context.Users
                    .Where(u => u.Account == account)
                    .Select(u => (long?)u.RoleId)
                    .FirstOrDefaultAsync();

                if (roleId == null)
                    return Ok(Array.Empty<DeviceDto>());

                var links = await _context.RoleDevices
                    .AsNoTracking()
                    .Where(rd => rd.RoleId == roleId.Value)
                    .ToListAsync();

                var deviceIds = links.Select(link => (int)link.DeviceId).ToHashSet();
                devices = devices.Where(device => deviceIds.Contains(device.Id)).ToList();
            }

            return Ok(devices.Select(ToDto));
        }

        [HttpGet("{id:int}")]
        public async Task<ActionResult<DeviceDto>> Get(int id)
        {
            var device = await _context.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id);
            if (device == null)
                return NotFound(new { detail = "Device not found" });

            return Ok(ToDto(device));
        }

        [HttpPost]
        public async Task<ActionResult<DeviceDto>> Post([FromBody] DeviceSaveDto dto)
        {
            var code = dto.Code.Trim();
            if (await _context.Devices.AnyAsync(d => d.Code == code))
                return Conflict(new { detail = $"Device with code \"{code}\" already exists" });

            var now = DateTime.UtcNow;
            var device = new Device
            {
                Code = code,
                Name = dto.Name?.Trim(),
                DeviceType = dto.DeviceType?.Trim(),
                Params = dto.Params,
                Lat = dto.Lat,
                Lng = dto.Lng,
                IsActive = dto.IsActive ?? true,
                Status = dto.Status,
                CreatedDate = now,
                UpdatedDate = now
            };

            _context.Devices.Add(device);
            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                return Conflict(new { detail = $"Device with code \"{code}\" already exists" });
            }

            return CreatedAtAction(nameof(Get), new { id = device.Id }, ToDto(device));
        }

        [HttpPut("{id:int}")]
        public async Task<ActionResult<DeviceDto>> Put(int id, [FromBody] DeviceSaveDto dto)
        {
            var device = await _context.Devices.FirstOrDefaultAsync(d => d.Id == id);
            if (device == null)
                return NotFound(new { detail = "Device not found" });

            var code = dto.Code.Trim();
            if (code != device.Code && await _context.Devices.AnyAsync(d => d.Code == code && d.Id != id))
                return Conflict(new { detail = $"Device with code \"{code}\" already exists" });

            device.Code = code;
            device.Name = dto.Name?.Trim();
            device.DeviceType = dto.DeviceType?.Trim();
            device.Params = dto.Params;
            device.Lat = dto.Lat;
            device.Lng = dto.Lng;
            if (dto.IsActive.HasValue) device.IsActive = dto.IsActive.Value;
            device.Status = dto.Status;
            device.UpdatedDate = DateTime.UtcNow;

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                return Conflict(new { detail = $"Device with code \"{code}\" already exists" });
            }
            return Ok(ToDto(device));
        }

        [HttpDelete("{id:int}")]
        public async Task<IActionResult> Delete(int id)
        {
            var device = await _context.Devices.FirstOrDefaultAsync(d => d.Id == id);
            if (device == null)
                return NotFound(new { detail = "Device not found" });

            _context.Devices.Remove(device);
            await _context.SaveChangesAsync();
            return Ok(new { message = "Device deleted" });
        }

        private static DeviceDto ToDto(Device d) => new()
        {
            Id = d.Id,
            Code = d.Code,
            Name = d.Name,
            DeviceType = d.DeviceType,
            Params = d.Params,
            Lat = d.Lat,
            Lng = d.Lng,
            IsActive = d.IsActive,
            Status = d.Status,
            CreatedDate = d.CreatedDate,
            UpdatedDate = d.UpdatedDate
        };
    }
}
