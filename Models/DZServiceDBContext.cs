using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace aspnet_postgres_ai.Models
{
    public class DZServiceDBContext : DbContext
    {
        public DZServiceDBContext(DbContextOptions<DZServiceDBContext> options) : base(options)
        {
        }

        public virtual DbSet<User> Users { get; set; }
        public virtual DbSet<Device> Devices { get; set; }
        public virtual DbSet<Role> Roles { get; set; }
        public virtual DbSet<RoleDevice> RoleDevices { get; set; }
        public virtual DbSet<DeviceEvent> Events { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            // The PostgreSQL database is shared with the Python reference app, so
            // table and column names are mapped to its existing lowercase schema.
            modelBuilder.Entity<User>(entity =>
            {
                entity.ToTable("users");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Id).HasColumnName("id");
                entity.Property(e => e.Account).HasColumnName("account").HasMaxLength(50);
                entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(50);
                entity.Property(e => e.Email).HasColumnName("email").HasMaxLength(50);
                entity.Property(e => e.Pwd).HasColumnName("pwd").HasMaxLength(200);
                entity.Property(e => e.IsActive).HasColumnName("isactive");
                entity.Property(e => e.RoleId).HasColumnName("roleid");
                entity.Property(e => e.CreatedDate).HasColumnName("createddate");
                entity.Property(e => e.UpdatedDate).HasColumnName("updateddate");
                entity.HasIndex(e => e.Account).IsUnique();
            });

            modelBuilder.Entity<Device>(entity =>
            {
                entity.ToTable("devices");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Id).HasColumnName("id");
                entity.Property(e => e.Code).HasColumnName("code").HasMaxLength(50);
                entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(50);
                entity.Property(e => e.DeviceType).HasColumnName("devicetype").HasMaxLength(20);
                entity.Property(e => e.Params).HasColumnName("params").HasMaxLength(200);
                entity.Property(e => e.Lat).HasColumnName("lat").HasColumnType("numeric(9,6)");
                entity.Property(e => e.Lng).HasColumnName("lng").HasColumnType("numeric(9,6)");
                entity.Property(e => e.IsActive).HasColumnName("isactive");
                entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(20);
                entity.Property(e => e.CreatedDate).HasColumnName("createddate");
                entity.Property(e => e.UpdatedDate).HasColumnName("updateddate");
                entity.HasIndex(e => e.Code).IsUnique();
            });

            modelBuilder.Entity<Role>(entity =>
            {
                entity.ToTable("roles");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Id).HasColumnName("id");
                entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(50);
                entity.Property(e => e.CreatedDate).HasColumnName("createddate");
                entity.Property(e => e.UpdatedDate).HasColumnName("updateddate");
            });

            modelBuilder.Entity<RoleDevice>(entity =>
            {
                entity.ToTable("roledevices");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Id).HasColumnName("id");
                entity.Property(e => e.RoleId).HasColumnName("roleid");
                entity.Property(e => e.DeviceId).HasColumnName("deviceid");
                entity.HasIndex(e => e.RoleId);
                entity.HasIndex(e => e.DeviceId);
            });

            modelBuilder.Entity<DeviceEvent>(entity =>
            {
                entity.ToTable("events");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Id).HasColumnName("id");
                entity.Property(e => e.DeviceId).HasColumnName("deviceid").HasMaxLength(50);
                entity.Property(e => e.DeviceName).HasColumnName("devicename").HasMaxLength(100);
                entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(50);
                entity.Property(e => e.Type).HasColumnName("type").HasMaxLength(50);
                entity.Property(e => e.EventTime).HasColumnName("eventtime").HasMaxLength(50);
                entity.Property(e => e.CreatedDate).HasColumnName("createddate");
                entity.HasIndex(e => e.DeviceId);
            });

            // The reference database uses "timestamp without time zone". Npgsql
            // refuses to write DateTime values whose Kind is Utc into those columns,
            // so normalise the Kind on the way in and out:
            //   * writing: Utc/Local -> Unspecified (same ticks, no conversion)
            //   * reading: Unspecified -> Utc (matches DateTime.UtcNow used by the API)
            var dateTimeConverter = new ValueConverter<DateTime, DateTime>(
                value => DateTime.SpecifyKind(value, DateTimeKind.Unspecified),
                value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

            var nullableDateTimeConverter = new ValueConverter<DateTime?, DateTime?>(
                value => value.HasValue
                    ? DateTime.SpecifyKind(value.Value, DateTimeKind.Unspecified)
                    : value,
                value => value.HasValue
                    ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)
                    : value);

            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    if (property.ClrType == typeof(DateTime))
                    {
                        property.SetColumnType("timestamp without time zone");
                        property.SetValueConverter(dateTimeConverter);
                    }
                    else if (property.ClrType == typeof(DateTime?))
                    {
                        property.SetColumnType("timestamp without time zone");
                        property.SetValueConverter(nullableDateTimeConverter);
                    }
                }
            }
        }
    }
}
