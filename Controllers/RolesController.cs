using aspnet_postgres_ai.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace aspnet_postgres_ai.Controllers
{
    [Route("api/roles")]
    [ApiController]
    [Authorize]
    public class RolesController : ControllerBase
    {
        private readonly DZServiceDBContext _context;

        public RolesController(DZServiceDBContext context)
        {
            _context = context;
        }

        [HttpGet]
        public async Task<ActionResult<IEnumerable<RoleDto>>> Get()
        {
            var roles = await _context.Roles.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
            var links = await _context.RoleDevices.AsNoTracking().ToListAsync();
            var devices = await _context.Devices.AsNoTracking().ToListAsync();

            return Ok(roles.Select(role => ToDto(role, links, devices)));
        }

        [HttpGet("{id:int}")]
        public async Task<ActionResult<RoleDto>> Get(int id)
        {
            var role = await _context.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id);
            if (role == null)
                return NotFound(new { detail = "Role not found" });

            var links = await _context.RoleDevices.AsNoTracking().Where(rd => rd.RoleId == id).ToListAsync();
            var devices = await _context.Devices.AsNoTracking().ToListAsync();

            return Ok(ToDto(role, links, devices));
        }

        [HttpPost]
        public async Task<ActionResult<RoleDto>> Post([FromBody] RoleSaveDto dto)
        {
            var now = DateTime.UtcNow;
            var role = new Role
            {
                Name = dto.Name.Trim(),
                CreatedDate = now,
                UpdatedDate = now
            };

            _context.Roles.Add(role);
            await _context.SaveChangesAsync();

            var deviceIds = await ResolveDeviceIds(dto.DeviceIds);
            foreach (var deviceId in deviceIds)
                _context.RoleDevices.Add(new RoleDevice { RoleId = role.Id, DeviceId = deviceId });

            await _context.SaveChangesAsync();

            return Ok(await BuildDto(role));
        }

        [HttpPut("{id:int}")]
        public async Task<ActionResult<RoleDto>> Put(int id, [FromBody] RoleSaveDto dto)
        {
            var role = await _context.Roles.FirstOrDefaultAsync(r => r.Id == id);
            if (role == null)
                return NotFound(new { detail = "Role not found" });

            role.Name = dto.Name.Trim();
            role.UpdatedDate = DateTime.UtcNow;

            var existingLinks = await _context.RoleDevices.Where(rd => rd.RoleId == id).ToListAsync();
            _context.RoleDevices.RemoveRange(existingLinks);

            var deviceIds = await ResolveDeviceIds(dto.DeviceIds);
            foreach (var deviceId in deviceIds)
                _context.RoleDevices.Add(new RoleDevice { RoleId = role.Id, DeviceId = deviceId });

            await _context.SaveChangesAsync();

            return Ok(await BuildDto(role));
        }

        [HttpDelete("{id:int}")]
        public async Task<IActionResult> Delete(int id)
        {
            var role = await _context.Roles.FirstOrDefaultAsync(r => r.Id == id);
            if (role == null)
                return NotFound(new { detail = "Role not found" });

            var links = await _context.RoleDevices.Where(rd => rd.RoleId == id).ToListAsync();
            _context.RoleDevices.RemoveRange(links);
            _context.Roles.Remove(role);

            await _context.SaveChangesAsync();
            return Ok(new { message = "Role deleted" });
        }

        private async Task<List<long>> ResolveDeviceIds(IEnumerable<int>? deviceIds)
        {
            if (deviceIds == null)
                return new List<long>();

            var requested = deviceIds.Distinct().Select(value => (long)value).ToHashSet();
            if (requested.Count == 0)
                return new List<long>();

            var existing = await _context.Devices.AsNoTracking().Select(d => d.Id).ToListAsync();
            return existing.Select(value => (long)value).Where(requested.Contains).ToList();
        }

        private async Task<RoleDto> BuildDto(Role role)
        {
            var links = await _context.RoleDevices.AsNoTracking().Where(rd => rd.RoleId == role.Id).ToListAsync();
            var devices = await _context.Devices.AsNoTracking().ToListAsync();
            return ToDto(role, links, devices);
        }

        private static RoleDto ToDto(Role role, IEnumerable<RoleDevice> links, IEnumerable<Device> devices)
        {
            var deviceIds = links
                .Where(link => link.RoleId == role.Id)
                .Select(link => (int)link.DeviceId)
                .ToHashSet();

            return new RoleDto
            {
                Id = role.Id,
                Name = role.Name,
                CreatedDate = role.CreatedDate,
                UpdatedDate = role.UpdatedDate,
                Devices = devices
                    .Where(device => deviceIds.Contains(device.Id))
                    .OrderBy(device => device.Id)
                    .Select(ToDeviceDto)
                    .ToList()
            };
        }

        private static DeviceDto ToDeviceDto(Device d) => new()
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
