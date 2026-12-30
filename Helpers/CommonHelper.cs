using System.Security.Cryptography;

namespace aspnet_postgres_ai.Helpers
{
    public static class CommonHelper
    {
        /// <summary>
        /// Verifies a plain-text password against the stored value.
        /// </summary>
        public static bool VerifyPassword(string? password, string? storedPassword)
        {
            if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(storedPassword))
                return false;

            // bcrypt hashes produced by the Python reference app (and by HashPassword below).
            if (storedPassword.StartsWith("$2", StringComparison.Ordinal))
            {
                try
                {
                    return BCrypt.Net.BCrypt.Verify(password, storedPassword);
                }
                catch (Exception)
                {
                    return false;
                }
            }

            // Older passwords created by the previous HashPassword implementation.
            if (storedPassword.Contains(':'))
                return VerifyHashedPassword(password, storedPassword);

            return CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(password),
                System.Text.Encoding.UTF8.GetBytes(storedPassword));
        }

        /// <summary>
        /// Hashes a password with bcrypt, matching the format used by the Python
        /// reference app so both backends can share the same users table.
        /// </summary>
        public static string HashPassword(string password)
        {
            return BCrypt.Net.BCrypt.HashPassword(password, workFactor: 12);
        }

        /// <summary>
        /// Verifies a password against a value produced by <see cref="HashPassword"/>.
        /// </summary>
        public static bool VerifyHashedPassword(string password, string storedPassword)
        {
            if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(storedPassword))
                return false;

            var parts = storedPassword.Split(':');
            if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0)
                return false;

            byte[] salt;
            byte[] expected;
            try
            {
                salt = Convert.FromHexString(parts[0]);
                expected = Convert.FromHexString(parts[1]);
            }
            catch (FormatException)
            {
                return false;
            }

            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
    }
}
