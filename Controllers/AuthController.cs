using aspnet_postgres_ai.Helpers;
using aspnet_postgres_ai.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace aspnet_postgres_ai.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class AuthController : ControllerBase
    {
        private readonly IConfiguration _config;
        private readonly DZServiceDBContext _context;

        public AuthController(IConfiguration config, DZServiceDBContext context)
        {
            _config = config;
            _context = context;
        }

        [HttpPost("test")]
        public IActionResult Test()
        {
            var users = _context.Users
                .Select(u => new UserDto
                {
                    Id = u.Id,
                    Account = u.Account,
                    Name = u.Name,
                    Email = u.Email,
                    IsActive = u.IsActive,
                    RoleId = u.RoleId,
                    CreatedDate = u.CreatedDate,
                    UpdatedDate = u.UpdatedDate
                })
                .ToList();
            return Ok(users);
        }

        [HttpPost("hashPwd")]
        public IActionResult HashPwd([FromBody] HashPwdRequest request)
        {
            var password = request.Pwd ?? request.Password ?? string.Empty;
            var hashedPwd = CommonHelper.HashPassword(password);
            return Ok(hashedPwd);
        }

        [HttpPost("token")]
        public IActionResult Token([FromBody] UserLogin request)
        {
            var password = request.Password ?? request.Pwd;
            var user = _context.Users.FirstOrDefault(u => u.Account == request.Account);
            if (user == null || !CommonHelper.VerifyPassword(password, user.Pwd))
                return Unauthorized(new { detail = "Account or Password error" });

            if (!user.IsActive)
                return BadRequest(new { detail = "Account is inactive" });

            var token = GenerateJwtToken(user);
            return Ok(new LoginResponseDto
            {
                AccessToken = token,
                TokenType = "bearer",
                User = ToDto(user)
            });
        }

        [Authorize]
        [HttpGet("me")]
        public IActionResult Me()
        {
            var account = User.FindFirstValue("account") ?? User.Identity?.Name;
            if (string.IsNullOrEmpty(account))
                return Unauthorized();

            var user = _context.Users.FirstOrDefault(u => u.Account == account);
            if (user == null)
                return Unauthorized();

            return Ok(ToDto(user));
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

        private string GenerateJwtToken(User user)
        {
            var secretKey = _config["JwtSettings:SecretKey"]
                ?? throw new InvalidOperationException("JwtSettings:SecretKey is missing in appsettings.json");
            var issuer = _config["JwtSettings:Issuer"];
            var audience = _config["JwtSettings:Audience"];

            var key = new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(secretKey));
            var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.Account),
                new Claim(ClaimTypes.Email, user.Email ?? string.Empty),
                new Claim("account", user.Account),
                new Claim("roleId", user.RoleId.ToString())
            };

            var token = new JwtSecurityToken(
                issuer: issuer,
                audience: audience,
                claims: claims,
                expires: DateTime.UtcNow.AddHours(8),
                signingCredentials: creds);

            return new JwtSecurityTokenHandler().WriteToken(token);
        }
    }

    public class HashPwdRequest
    {
        public string? Pwd { get; set; }
        public string? Password { get; set; }
    }
}
