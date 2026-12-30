namespace aspnet_postgres_ai.Models
{
    public class User
    {
        public int Id { get; set; }
        public string Account { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Pwd { get; set; } = string.Empty;
        public bool IsActive { get; set; } = true;

        // The existing PostgreSQL schema stores roleid as bigint.
        public long RoleId { get; set; }
        public DateTime CreatedDate { get; set; }
        public DateTime UpdatedDate { get; set; }
    }

    public class UserLogin
    {
        public string Account { get; set; } = string.Empty;

        // The Angular frontend sends "pwd"; FastAPI/React clients send
        // "password". Accept either so both clients can log in.
        public string? Pwd { get; set; }
        public string? Password { get; set; }
    }
}
