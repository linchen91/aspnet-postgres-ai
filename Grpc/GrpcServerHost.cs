using System.Net;
using aspnet_postgres_ai.Services;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace aspnet_postgres_ai.Grpc
{
    /// <summary>
    /// Builds the plaintext HTTP/2 (h2c) gRPC host on port 50051 (configurable
    /// with GRPC_HOST / GRPC_PORT) while the REST/WebSocket API keeps listening
    /// on its normal ASP.NET URLs.
    /// </summary>
    public static class GrpcServerHost
    {
        public const string DefaultHost = "0.0.0.0";
        public const int DefaultPort = 50051;

        public static WebApplication Build(IServiceProvider rootServices, string host, int port)
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.SetMinimumLevel(LogLevel.Warning);

            var shared = new SharedGrpcServices(
                rootServices.GetRequiredService<IServiceScopeFactory>(),
                rootServices.GetRequiredService<EventsService>(),
                rootServices.GetRequiredService<EventsBroadcaster>(),
                rootServices.GetRequiredService<IConfiguration>(),
                rootServices.GetRequiredService<ILoggerFactory>());

            builder.Services.AddSingleton(shared);
            builder.Services.AddSingleton<GrpcAuthInterceptor>();
            builder.Services.AddGrpc(options =>
            {
                options.Interceptors.Add<GrpcAuthInterceptor>();
            });

            builder.WebHost.ConfigureKestrel(options =>
            {
                void ConfigureListen(ListenOptions listenOptions) =>
                    listenOptions.Protocols = HttpProtocols.Http2;

                if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
                {
                    options.ListenLocalhost(port, ConfigureListen);
                }
                else if (IPAddress.TryParse(host, out var address))
                {
                    options.Listen(address, port, ConfigureListen);
                }
                else
                {
                    options.ListenAnyIP(port, ConfigureListen);
                }
            });

            var app = builder.Build();
            app.MapGrpcService<AuthGrpcService>();
            app.MapGrpcService<DeviceGrpcService>();
            app.MapGrpcService<EventGrpcService>();
            return app;
        }
    }
}
