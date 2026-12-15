namespace aspnet_postgres_ai.Models
{
    /// <summary>
    /// Join row between roles and devices. Mirrors the existing PostgreSQL
    /// "roledevices" table (id, roleid, deviceid).
    /// </summary>
    public class RoleDevice
    {
        public int Id { get; set; }
        public long RoleId { get; set; }
        public long DeviceId { get; set; }
    }
}
