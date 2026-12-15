namespace aspnet_postgres_ai.Models
{
    public class DeviceEvent
    {
        public int Id { get; set; }
        public string DeviceId { get; set; } = string.Empty;
        public string DeviceName { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public string EventTime { get; set; } = string.Empty;
        public DateTime CreatedDate { get; set; }
    }
}
