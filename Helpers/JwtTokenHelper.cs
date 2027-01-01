using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using aspnet_postgres_ai.Models;
using Microsoft.IdentityModel.Tokens;

namespace aspnet_postgres_ai.Helpers
{
    /// <summary>
    /// Shared JWT creation/validation for REST, WebSocket and gRPC transports.
    /// Tokens issued by the REST login endpoint are valid on every transport.
    /// </summary>
    public static class JwtTokenHelper
    {
        public static string CreateToken(IConfiguration configuration, User user)
        {
            var secretKey = configuration["JwtSettings:SecretKey"]
                ?? throw new InvalidOperationException("JwtSettings:SecretKey is missing in appsettings.json");
            var issuer = configuration["JwtSettings:Issuer"];
            var audience = configuration["JwtSettings:Audience"];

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

        /// <summary>
        /// Validates signature and lifetime and returns the account name from the
        /// token. Issuer/audience are not required so tokens issued by the Python
        /// reference app (which only carries <c>sub</c>) are accepted as well.
        /// </summary>
        public static bool TryValidateToken(IConfiguration configuration, string? token, out string account)
        {
            account = string.Empty;
            return TryValidateToken(configuration, token, out account, out _);
        }

        /// <summary>
        /// Same as <see cref="TryValidateToken(IConfiguration, string?, out string)"/>
        /// but also returns the Python-compatible reason on failure
        /// (<c>Invalid or expired token</c> when the JWT itself is rejected,
        /// <c>Token invalid</c> when it has no subject/account claim).
        /// </summary>
        public static bool TryValidateToken(
            IConfiguration configuration, string? token, out string account, out string error)
        {
            account = string.Empty;
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(token))
            {
                error = "Missing bearer token";
                return false;
            }

            var secretKey = configuration["JwtSettings:SecretKey"];
            if (string.IsNullOrEmpty(secretKey))
            {
                error = "Invalid or expired token";
                return false;
            }

            var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
            var parameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(secretKey)),
                ValidateLifetime = true,
                ValidateIssuer = false,
                ValidateAudience = false,
                ClockSkew = TimeSpan.FromMinutes(1)
            };

            try
            {
                var principal = handler.ValidateToken(token, parameters, out _);
                var value = principal.FindFirst("account")?.Value
                    ?? principal.FindFirst("unique_name")?.Value
                    ?? principal.FindFirst("sub")?.Value
                    ?? principal.FindFirst(ClaimTypes.Name)?.Value
                    ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                if (string.IsNullOrWhiteSpace(value))
                {
                    error = "Token invalid";
                    return false;
                }
                account = value;
                return true;
            }
            catch (Exception)
            {
                error = "Invalid or expired token";
                return false;
            }
        }

        /// <summary>Parses an <c>authorization: Bearer &lt;token&gt;</c> metadata value.</summary>
        public static string? ParseBearerToken(string? authorization)
        {
            if (string.IsNullOrWhiteSpace(authorization))
                return null;

            var parts = authorization.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || !string.Equals(parts[0], "bearer", StringComparison.OrdinalIgnoreCase))
                return null;

            var token = parts[1].Trim();
            return token.Length == 0 ? null : token;
        }
    }
}
