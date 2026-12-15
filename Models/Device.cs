namespace aspnet_postgres_ai.Models
{
    public class Device
    {
        public int Id { get; set; }
        public string Code { get; set; } = string.Empty;
        public string? Name { get; set; }
        public string? DeviceType { get; set; }
        public string? Params { get; set; }
        public double? Lat { get; set; }
        public double? Lng { get; set; }
        public bool IsActive { get; set; } = true;
        public string? Status { get; set; }
        public DateTime CreatedDate { get; set; }
        public DateTime UpdatedDate { get; set; }
    }
}
