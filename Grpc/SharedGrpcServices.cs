using aspnet_postgres_ai.Services;

namespace aspnet_postgres_ai.Grpc
{
    /// <summary>
    /// Shared instances from the HTTP application host so gRPC publishes and
    /// watches the exact same events as REST/WebSocket clients.
    /// </summary>
    public sealed class SharedGrpcServices
    {
        public SharedGrpcServices(
            IServiceScopeFactory scopeFactory,
            EventsService events,
            EventsBroadcaster broadcaster,
            IConfiguration configuration,
            ILoggerFactory loggerFactory)
        {
            ScopeFactory = scopeFactory;
            Events = events;
            Broadcaster = broadcaster;
            Configuration = configuration;
            LoggerFactory = loggerFactory;
        }

        public IServiceScopeFactory ScopeFactory { get; }
        public EventsService Events { get; }
        public EventsBroadcaster Broadcaster { get; }
        public IConfiguration Configuration { get; }
        public ILoggerFactory LoggerFactory { get; }
    }
}
