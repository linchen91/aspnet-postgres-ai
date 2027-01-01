using aspnet_postgres_ai.Helpers;
using aspnet_postgres_ai.Models;
using AspnetPostgres.V1;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;

namespace aspnet_postgres_ai.Grpc
{
    public sealed class AuthGrpcService : AuthService.AuthServiceBase
    {
        private readonly SharedGrpcServices _shared;

        public AuthGrpcService(SharedGrpcServices shared)
        {
            _shared = shared;
        }

        public override async Task<LoginResponse> Login(LoginRequest request, ServerCallContext context)
        {
            using var scope = _shared.ScopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DZServiceDBContext>();

            var user = await db.Users.FirstOrDefaultAsync(
                u => u.Account == request.Account, context.CancellationToken);
            if (user == null || !CommonHelper.VerifyPassword(request.Password, user.Pwd))
            {
                throw new RpcException(new Status(StatusCode.Unauthenticated, "Account or Password error"));
            }
            if (!user.IsActive)
            {
                throw new RpcException(new Status(StatusCode.PermissionDenied, "Account is inactive"));
            }

            var token = JwtTokenHelper.CreateToken(_shared.Configuration, user);
            return new LoginResponse { AccessToken = token, TokenType = "bearer" };
        }
    }
}
