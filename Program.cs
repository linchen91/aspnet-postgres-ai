using aspnet_postgres_ai.Grpc;
using aspnet_postgres_ai.Middleware;
using aspnet_postgres_ai.Models;
using aspnet_postgres_ai.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

// Data-analysis uploads are capped at 50 MB by the service, so allow a little
// headroom over Kestrel's 30 MB default request body limit.
builder.WebHost.ConfigureKestrel(options =>
    options.Limits.MaxRequestBodySize = 60L * 1024 * 1024);

builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
    options.MultipartBodyLengthLimit = 60L * 1024 * 1024);

builder.Services.AddDbContext<DZServiceDBContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

// Add services to the container.

builder.Services.AddControllers();
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddEndpointsApiExplorer();

// Dated backend log files under logs/<YYYY-MM-DD>.log, exposed through /api/logs/*.
var logStore = new LogFileStore(builder.Environment);
builder.Services.AddSingleton(logStore);
builder.Logging.AddProvider(new DailyFileLoggerProvider(logStore));

builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
        policy.WithOrigins(
                "http://localhost:4200",
                "http://127.0.0.1:4200")
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials());
});

var jwtSettings = builder.Configuration.GetSection("JwtSettings");
var secretKey = jwtSettings["SecretKey"];
var issuer = jwtSettings["Issuer"];
var audience = jwtSettings["Audience"];

var key = new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(
    secretKey ?? throw new InvalidOperationException("Missing JwtSettings:SecretKey configuration value")));

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        if (builder.Environment.IsDevelopment())
        {
            // Surface the IdentityModel reason (e.g. IDX10223: token expired)
            // in the WWW-Authenticate header when a token is rejected.
            options.IncludeErrorDetails = true;
        }

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = issuer,
            ValidAudience = audience,
            IssuerSigningKey = key
        };

        // Browser EventSource clients cannot set Authorization headers, so the
        // live events stream also accepts the JWT via ?token=.
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                if (string.IsNullOrEmpty(context.Token) &&
                    string.IsNullOrWhiteSpace(context.Request.Headers.Authorization.ToString()) &&
                    context.Request.Path.StartsWithSegments("/api/events/stream"))
                {
                    var token = context.Request.Query["token"].ToString();
                    if (!string.IsNullOrWhiteSpace(token))
                    {
                        context.Token = token;
                    }
                }
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization();

// Traffic news provider (BR.de feed) with a two-minute in-memory cache.
builder.Services.AddHttpClient(NewsService.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(20);
});
builder.Services.AddSingleton<NewsService>();
builder.Services.AddSingleton<EventsBroadcaster>();
builder.Services.AddSingleton<EventsService>();
builder.Services.AddSingleton<MetricsService>();

// LLM (OpenAI-compatible) and web-search clients for the AI search pipeline.
builder.Services.AddHttpClient(LlmService.HttpClientName, client =>
{
    // Data-analysis narratives can take several minutes on slow providers; the
    // service applies its own per-request timeout on top of this.
    client.Timeout = TimeSpan.FromSeconds(300);
});
builder.Services.AddHttpClient(AiSearchService.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(50);
});
builder.Services.AddSingleton<LlmService>();
builder.Services.AddSingleton<AiSearchService>();
builder.Services.AddSingleton<AiSummaryService>();
builder.Services.AddSingleton<DataAnalysisService>();
builder.Services.AddSingleton<TrafficService>();

builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "aspnet-postgres-ai API", Version = "v1" });

    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter 'Bearer' [space] and then your valid token in the text input below."
    });

    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecuritySchemeReference("Bearer", document),
            new List<string>()
        }
    });
});

var app = builder.Build();

// Create the database schema and starter data on first run (no EF migrations in
// this project). If PostgreSQL is unreachable we keep the API up so the frontend
// can still show a useful connection error instead of the process exiting.
using (var scope = app.Services.CreateScope())
{
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try
    {
        var db = scope.ServiceProvider.GetRequiredService<DZServiceDBContext>();
        db.Database.EnsureCreated();
        SeedData.EnsurePostgresSchema(db);
        SeedData.EnsureSeeded(db);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Database initialization failed. Check ConnectionStrings:DefaultConnection.");
    }
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
    // The Angular dev server proxies plain HTTP to this app. Redirecting to HTTPS
    // would break that proxy, so only redirect outside Development.
}
else
{
    app.UseHttpsRedirection();
}

app.UseCors("Frontend");

app.UseWebSockets();

// Prometheus metrics (route-template labels), exposed at GET /metrics.
app.UseMiddleware<MetricsMiddleware>();

// One API I/O line per request (method, path, status, duration, textual bodies).
app.UseMiddleware<ApiIoLoggingMiddleware>();

app.UseAuthentication();

app.UseAuthorization();

app.MapControllers();

app.MapGet("/metrics", (MetricsService metrics) =>
    Results.Content(metrics.Render(), "text/plain; version=0.0.4; charset=utf-8"));

// Pre-warm the traffic news cache in the background so startup is not blocked
// when BR.de is slow or unreachable (matching the Python app's preload_cache).
_ = Task.Run(async () =>
{
    try
    {
        var news = app.Services.GetRequiredService<NewsService>();
        await news.PreloadAsync(CancellationToken.None);
    }
    catch (Exception ex)
    {
        var logger = app.Services.GetRequiredService<ILogger<Program>>();
        logger.LogWarning(ex, "Traffic cache pre-warm failed - first request will fetch live");
    }
});

var grpcHost = Environment.GetEnvironmentVariable("GRPC_HOST")
    ?? builder.Configuration["GRPC_HOST"]
    ?? GrpcServerHost.DefaultHost;
var grpcPort = GrpcServerHost.DefaultPort;
var configuredGrpcPort = Environment.GetEnvironmentVariable("GRPC_PORT")
    ?? builder.Configuration["GRPC_PORT"];
if (!string.IsNullOrWhiteSpace(configuredGrpcPort) && int.TryParse(configuredGrpcPort, out var parsedGrpcPort))
{
    grpcPort = parsedGrpcPort;
}

var grpcApp = GrpcServerHost.Build(app.Services, grpcHost, grpcPort);
await grpcApp.StartAsync();
var startupLogger = app.Services.GetRequiredService<ILogger<Program>>();
startupLogger.LogInformation("gRPC server listening on {Host}:{Port}", grpcHost, grpcPort);

try
{
    await app.RunAsync();
}
finally
{
    await grpcApp.StopAsync(TimeSpan.FromSeconds(5));
    await grpcApp.DisposeAsync();
}
