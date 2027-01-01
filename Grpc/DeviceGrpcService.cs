using aspnet_postgres_ai.Models;
using AspnetPostgres.V1;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using DeviceEntity = aspnet_postgres_ai.Models.Device;
using ProtoDevice = AspnetPostgres.V1.Device;

namespace aspnet_postgres_ai.Grpc
{
    public sealed class DeviceGrpcService : DeviceService.DeviceServiceBase
    {
        private readonly SharedGrpcServices _shared;

        public DeviceGrpcService(SharedGrpcServices shared)
        {
            _shared = shared;
        }

        public override async Task<ListDevicesResponse> ListDevices(
            ListDevicesRequest request, ServerCallContext context)
        {
            using var scope = _shared.ScopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DZServiceDBContext>();

            var query = db.Devices.AsNoTracking().AsQueryable();
            var account = request.UserAccount?.Trim();
            if (!string.IsNullOrWhiteSpace(account))
            {
                var roleId = await db.Users
                    .Where(u => u.Account == account)
                    .Select(u => (long?)u.RoleId)
                    .FirstOrDefaultAsync(context.CancellationToken);

                if (roleId == null)
                {
                    return new ListDevicesResponse();
                }

                var links = await db.RoleDevices
                    .AsNoTracking()
                    .Where(rd => rd.RoleId == roleId.Value)
                    .ToListAsync(context.CancellationToken);
                var deviceIds = links.Select(link => link.DeviceId).ToHashSet();
                var filtered = await db.Devices.AsNoTracking()
                    .OrderBy(d => d.Id)
                    .ToListAsync(context.CancellationToken);
                var devices = filtered.Where(device => deviceIds.Contains(device.Id)).ToList();

                var result = new ListDevicesResponse();
                result.Devices.AddRange(devices.Select(ToProto));
                return result;
            }

            var all = await query.OrderBy(d => d.Id).ToListAsync(context.CancellationToken);
            var response = new ListDevicesResponse();
            response.Devices.AddRange(all.Select(ToProto));
            return response;
        }

        public override async Task<ProtoDevice> GetDevice(
            GetDeviceRequest request, ServerCallContext context)
        {
            using var scope = _shared.ScopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DZServiceDBContext>();
            var device = await db.Devices.AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == request.DeviceId, context.CancellationToken);
            if (device == null)
            {
                throw new RpcException(new Status(StatusCode.NotFound, "Device not found"));
            }
            return ToProto(device);
        }

        public override async Task<ProtoDevice> CreateDevice(
            CreateDeviceRequest request, ServerCallContext context)
        {
            using var scope = _shared.ScopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DZServiceDBContext>();

            var now = DateTime.UtcNow;
            var device = new DeviceEntity
            {
                Code = request.Code,
                IsActive = request.HasIsActive ? request.IsActive : true,
                CreatedDate = now,
                UpdatedDate = now
            };
            if (request.HasName) device.Name = request.Name;
            if (request.HasDeviceType) device.DeviceType = request.DeviceType;
            if (request.HasParams) device.Params = request.Params;
            if (request.HasLat) device.Lat = request.Lat;
            if (request.HasLng) device.Lng = request.Lng;
            if (request.HasStatus) device.Status = request.Status;

            if (await db.Devices.AnyAsync(d => d.Code == request.Code, context.CancellationToken))
            {
                throw new RpcException(new Status(
                    StatusCode.AlreadyExists,
                    $"Device with code \"{request.Code}\" already exists"));
            }

            db.Devices.Add(device);
            try
            {
                await db.SaveChangesAsync(context.CancellationToken);
            }
            catch (DbUpdateException)
            {
                throw new RpcException(new Status(
                    StatusCode.AlreadyExists,
                    $"Device with code \"{request.Code}\" already exists"));
            }

            return ToProto(device);
        }

        public override async Task<ProtoDevice> UpdateDevice(
            UpdateDeviceRequest request, ServerCallContext context)
        {
            using var scope = _shared.ScopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DZServiceDBContext>();
            var device = await db.Devices
                .FirstOrDefaultAsync(d => d.Id == request.DeviceId, context.CancellationToken);
            if (device == null)
            {
                throw new RpcException(new Status(StatusCode.NotFound, "Device not found"));
            }

            var newCode = request.HasCode ? request.Code : device.Code;
            if (request.HasCode)
            {
                if (newCode != device.Code &&
                    await db.Devices.AnyAsync(d => d.Code == newCode && d.Id != device.Id, context.CancellationToken))
                {
                    throw new RpcException(new Status(
                        StatusCode.AlreadyExists,
                        $"Device with code \"{newCode}\" already exists"));
                }
                device.Code = newCode;
            }
            if (request.HasName) device.Name = request.Name;
            if (request.HasDeviceType) device.DeviceType = request.DeviceType;
            if (request.HasParams) device.Params = request.Params;
            if (request.HasLat) device.Lat = request.Lat;
            if (request.HasLng) device.Lng = request.Lng;
            if (request.HasIsActive) device.IsActive = request.IsActive;
            if (request.HasStatus) device.Status = request.Status;
            device.UpdatedDate = DateTime.UtcNow;

            try
            {
                await db.SaveChangesAsync(context.CancellationToken);
            }
            catch (DbUpdateException)
            {
                throw new RpcException(new Status(
                    StatusCode.AlreadyExists,
                    $"Device with code \"{newCode}\" already exists"));
            }

            return ToProto(device);
        }

        public override async Task<DeleteDeviceResponse> DeleteDevice(
            DeleteDeviceRequest request, ServerCallContext context)
        {
            using var scope = _shared.ScopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DZServiceDBContext>();
            var device = await db.Devices
                .FirstOrDefaultAsync(d => d.Id == request.DeviceId, context.CancellationToken);
            if (device == null)
            {
                throw new RpcException(new Status(StatusCode.NotFound, "Device not found"));
            }

            db.Devices.Remove(device);
            await db.SaveChangesAsync(context.CancellationToken);
            return new DeleteDeviceResponse { Message = "Device deleted" };
        }

        private static ProtoDevice ToProto(DeviceEntity device)
        {
            var message = new ProtoDevice
            {
                Id = device.Id,
                Code = device.Code ?? string.Empty
            };
            if (device.Name != null) message.Name = device.Name;
            if (device.DeviceType != null) message.DeviceType = device.DeviceType;
            if (device.Params != null) message.Params = device.Params;
            if (device.Lat.HasValue) message.Lat = device.Lat.Value;
            if (device.Lng.HasValue) message.Lng = device.Lng.Value;
            message.IsActive = device.IsActive;
            if (device.Status != null) message.Status = device.Status;

            message.CreatedDate = ToTimestamp(device.CreatedDate);
            message.UpdatedDate = ToTimestamp(device.UpdatedDate);
            return message;
        }

        private static Timestamp ToTimestamp(DateTime value)
        {
            var utc = DateTime.SpecifyKind(value, DateTimeKind.Utc);
            return Timestamp.FromDateTime(utc);
        }
    }
}
