using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace aspnet_postgres_ai.Models
{
    public class UserDto
    {
        public int Id { get; set; }
        public string Account { get; set; } = string.Empty;
        public string? Name { get; set; }
        public string? Email { get; set; }
        public bool IsActive { get; set; }
        public long RoleId { get; set; }
        public DateTime CreatedDate { get; set; }
        public DateTime UpdatedDate { get; set; }
    }

    public class UserCreateDto
    {
        [Required, MaxLength(50)]
        public string Account { get; set; } = string.Empty;

        [MaxLength(50)]
        public string? Name { get; set; }

        [MaxLength(50)]
        public string? Email { get; set; }

        [Required, MinLength(1), MaxLength(100)]
        public string Pwd { get; set; } = string.Empty;

        public bool? IsActive { get; set; }
        public long? RoleId { get; set; }
    }

    public class UserUpdateDto
    {
        [MaxLength(50)]
        public string? Account { get; set; }

        [MaxLength(50)]
        public string? Name { get; set; }

        [MaxLength(50)]
        public string? Email { get; set; }

        [MaxLength(100)]
        public string? Pwd { get; set; }

        public bool? IsActive { get; set; }
        public long? RoleId { get; set; }
    }

    public class DeviceDto
    {
        public int Id { get; set; }
        public string Code { get; set; } = string.Empty;
        public string? Name { get; set; }
        public string? DeviceType { get; set; }
        public string? Params { get; set; }
        public double? Lat { get; set; }
        public double? Lng { get; set; }
        public bool IsActive { get; set; }
        public string? Status { get; set; }
        public DateTime CreatedDate { get; set; }
        public DateTime UpdatedDate { get; set; }
    }

    public class DeviceSaveDto
    {
        [Required, MaxLength(50)]
        public string Code { get; set; } = string.Empty;

        [MaxLength(100)]
        public string? Name { get; set; }

        [MaxLength(50)]
        public string? DeviceType { get; set; }

        [MaxLength(200)]
        public string? Params { get; set; }

        public double? Lat { get; set; }
        public double? Lng { get; set; }
        public bool? IsActive { get; set; }

        [MaxLength(50)]
        public string? Status { get; set; }
    }

    public class RoleDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public List<DeviceDto> Devices { get; set; } = new();
        public DateTime CreatedDate { get; set; }
        public DateTime UpdatedDate { get; set; }
    }

    public class RoleSaveDto
    {
        [Required, MaxLength(100)]
        public string Name { get; set; } = string.Empty;

        public List<int>? DeviceIds { get; set; }
    }

    public class EventInDto
    {
        [Required]
        public string DeviceId { get; set; } = string.Empty;

        [Required]
        public string DeviceName { get; set; } = string.Empty;

        [Required]
        public string Status { get; set; } = string.Empty;

        [Required]
        public string Type { get; set; } = string.Empty;

        public string? EventTime { get; set; }
    }

    public class EventDto
    {
        public string DeviceId { get; set; } = string.Empty;
        public string DeviceName { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public string EventTime { get; set; } = string.Empty;
    }

    public class LoginResponseDto
    {
        public string AccessToken { get; set; } = string.Empty;
        public string TokenType { get; set; } = "bearer";
        public UserDto? User { get; set; }
    }

    public class AiSearchRequest
    {
        public string? Query { get; set; }
    }

    public class TrafficRequest
    {
        public string? Url { get; set; }
        public double? Conf { get; set; }

        [JsonPropertyName("vehicle_classes")]
        public List<string>? VehicleClasses { get; set; }
    }

    public class NewsMessageDto
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("category")]
        public string Category { get; set; } = string.Empty;

        [JsonPropertyName("category_id")]
        public string CategoryId { get; set; } = string.Empty;

        [JsonPropertyName("headline")]
        public string Headline { get; set; } = string.Empty;

        [JsonPropertyName("description")]
        public string Description { get; set; } = string.Empty;

        [JsonPropertyName("time")]
        public string Time { get; set; } = string.Empty;

        [JsonPropertyName("visualization")]
        public string Visualization { get; set; } = string.Empty;

        [JsonPropertyName("lat")]
        public double Lat { get; set; }

        [JsonPropertyName("lon")]
        public double Lon { get; set; }

        [JsonPropertyName("both_directions")]
        public bool BothDirections { get; set; }
    }

    public class NewsResponseDto
    {
        [JsonPropertyName("summary")]
        public string Summary { get; set; } = string.Empty;

        [JsonPropertyName("timestamp")]
        public string Timestamp { get; set; } = string.Empty;

        [JsonPropertyName("total")]
        public int Total { get; set; }

        [JsonPropertyName("messages")]
        public List<NewsMessageDto> Messages { get; set; } = new();
    }
}
