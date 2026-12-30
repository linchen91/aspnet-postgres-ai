using aspnet_postgres_ai.Helpers;
using aspnet_postgres_ai.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace aspnet_postgres_ai.Controllers
{
    [Route("api/users")]
    [ApiController]
    [Authorize]
    public class UserController : ControllerBase
    {
        private readonly DZServiceDBContext _context;

        public UserController(DZServiceDBContext context)
        {
            _context = context;
        }

        [HttpGet]
        public async Task<ActionResult<IEnumerable<UserDto>>> Get()
        {
            var users = await _context.Users.AsNoTracking().OrderBy(u => u.Id).ToListAsync();
            return Ok(users.Select(ToDto));
        }

        [HttpGet("{id:int}")]
        public async Task<ActionResult<UserDto>> Get(int id)
        {
            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id);
            if (user == null)
                return NotFound(new { detail = "User not found" });

            return Ok(ToDto(user));
        }

        [HttpPost]
        public async Task<ActionResult<UserDto>> Post([FromBody] UserCreateDto dto)
        {
            var account = dto.Account.Trim();
            if (await _context.Users.AnyAsync(u => u.Account == account))
                return Conflict(new { detail = $"User with account \"{account}\" already exists" });

            var now = DateTime.UtcNow;
            var user = new User
            {
                Account = account,
                Name = dto.Name?.Trim() ?? string.Empty,
                Email = dto.Email?.Trim() ?? string.Empty,
                Pwd = CommonHelper.HashPassword(dto.Pwd),
                IsActive = dto.IsActive ?? true,
                RoleId = dto.RoleId ?? 1,
                CreatedDate = now,
                UpdatedDate = now
            };

            _context.Users.Add(user);
            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                return Conflict(new { detail = $"User with account \"{account}\" already exists" });
            }

            return CreatedAtAction(nameof(Get), new { id = user.Id }, ToDto(user));
        }

        [HttpPut("{id:int}")]
        public async Task<ActionResult<UserDto>> Put(int id, [FromBody] UserUpdateDto dto)
        {
            var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == id);
            if (user == null)
                return NotFound(new { detail = "User not found" });

            if (dto.Account != null)
            {
                var account = dto.Account.Trim();
                if (account.Length > 0 && account != user.Account)
                {
                    if (await _context.Users.AnyAsync(u => u.Account == account && u.Id != id))
                        return Conflict(new { detail = $"User with account \"{account}\" already exists" });
                    user.Account = account;
                }
            }

            if (dto.Name != null) user.Name = dto.Name.Trim();
            if (dto.Email != null) user.Email = dto.Email.Trim();
            if (!string.IsNullOrEmpty(dto.Pwd)) user.Pwd = CommonHelper.HashPassword(dto.Pwd);
            if (dto.IsActive.HasValue) user.IsActive = dto.IsActive.Value;
            if (dto.RoleId.HasValue) user.RoleId = dto.RoleId.Value;

            user.UpdatedDate = DateTime.UtcNow;
            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                return Conflict(new { detail = $"User with account \"{user.Account}\" already exists" });
            }

            return Ok(ToDto(user));
        }

        [HttpDelete("{id:int}")]
        public async Task<IActionResult> Delete(int id)
        {
            var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == id);
            if (user == null)
                return NotFound(new { detail = "User not found" });

            _context.Users.Remove(user);
            await _context.SaveChangesAsync();
            return Ok(new { message = "User deleted" });
        }

        private static UserDto ToDto(User user) => new()
        {
            Id = user.Id,
            Account = user.Account,
            Name = user.Name,
            Email = user.Email,
            IsActive = user.IsActive,
            RoleId = user.RoleId,
            CreatedDate = user.CreatedDate,
            UpdatedDate = user.UpdatedDate
        };
    }
}
