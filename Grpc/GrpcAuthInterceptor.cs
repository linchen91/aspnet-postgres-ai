using aspnet_postgres_ai.Helpers;
using aspnet_postgres_ai.Models;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.EntityFrameworkCore;

namespace aspnet_postgres_ai.Grpc
{
    /// <summary>
    /// Validates <c>authorization: Bearer &lt;jwt&gt;</c> metadata for every gRPC
    /// method except the public <c>AuthService.Login</c> RPC, mirroring the
    /// Python reference app's <c>AuthInterceptor</c>.
    /// </summary>
    public sealed class GrpcAuthInterceptor : Interceptor
    {
        private const string PublicLoginMethod = "/aspnet_postgres.v1.AuthService/Login";
        private const string AuthMetadataKey = "authorization";

        private readonly SharedGrpcServices _shared;
        private readonly ILogger<GrpcAuthInterceptor> _logger;

        public GrpcAuthInterceptor(SharedGrpcServices shared, ILogger<GrpcAuthInterceptor> logger)
        {
            _shared = shared;
            _logger = logger;
        }

        public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
            TRequest request,
            ServerCallContext context,
            UnaryServerMethod<TRequest, TResponse> continuation)
        {
            await AuthenticateAsync(context);
            return await continuation(request, context);
        }

        public override async Task ServerStreamingServerHandler<TRequest, TResponse>(
            TRequest request,
            IServerStreamWriter<TResponse> responseStream,
            ServerCallContext context,
            ServerStreamingServerMethod<TRequest, TResponse> continuation)
        {
            await AuthenticateAsync(context);
            await continuation(request, responseStream, context);
        }

        private async Task AuthenticateAsync(ServerCallContext context)
        {
            if (string.Equals(context.Method, PublicLoginMethod, StringComparison.Ordinal))
                return;

            string? authorization = null;
            foreach (var entry in context.RequestHeaders)
            {
                if (string.Equals(entry.Key, AuthMetadataKey, StringComparison.OrdinalIgnoreCase))
                {
                    authorization = entry.IsBinary ? null : entry.Value;
                    break;
                }
            }

            var token = JwtTokenHelper.ParseBearerToken(authorization);
            if (token == null)
            {
                throw new RpcException(new Status(StatusCode.Unauthenticated, "Missing bearer token"));
            }

            if (!JwtTokenHelper.TryValidateToken(_shared.Configuration, token, out var account, out var error))
            {
                throw new RpcException(new Status(StatusCode.Unauthenticated, error));
            }

            try
            {
                using var scope = _shared.ScopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<DZServiceDBContext>();
                var exists = await db.Users.AsNoTracking()
                    .AnyAsync(u => u.Account == account, context.CancellationToken);
                if (!exists)
                {
                    throw new RpcException(new Status(StatusCode.Unauthenticated, "User not found"));
                }
            }
            catch (RpcException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "gRPC authentication failed unexpectedly");
                throw new RpcException(new Status(StatusCode.Unavailable, "Authentication service unavailable"));
            }
        }
    }
}
