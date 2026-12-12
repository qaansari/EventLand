using System.Threading.RateLimiting;
using EventLand.Api.Hubs;
using EventLand.Api.Middleware;
using EventLand.Application.Interfaces;
using EventLand.Infrastructure;
using EventLand.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

// Optional untracked YAML & JSON secret override files (gitignored & excluded from publish/Docker)
builder.Configuration
    .AddYamlFile("secrets.yml", optional: true, reloadOnChange: true)
    .AddYamlFile($"secrets.{builder.Environment.EnvironmentName}.yml", optional: true, reloadOnChange: true)
    .AddYamlFile("secrets.live.yml", optional: true, reloadOnChange: true)
    .AddJsonFile("appsettings.local.json", optional: true, reloadOnChange: true)
    .AddJsonFile($"appsettings.{builder.Environment.EnvironmentName}.local.json", optional: true, reloadOnChange: true);

var customSecretsYamlPath = Environment.GetEnvironmentVariable("SECRETS_YAML_PATH")
                            ?? builder.Configuration["Secrets:YamlPath"];
if (!string.IsNullOrWhiteSpace(customSecretsYamlPath))
{
    var fullPath = Path.GetFullPath(customSecretsYamlPath);
    var dir = Path.GetDirectoryName(fullPath);
    var fileName = Path.GetFileName(fullPath);
    if (!string.IsNullOrWhiteSpace(dir) && !string.IsNullOrWhiteSpace(fileName))
    {
        builder.Configuration.AddYamlFile(
            provider: new PhysicalFileProvider(dir),
            path: fileName,
            optional: false,
            reloadOnChange: true);
    }
}

// Re-apply environment variables and command-line args so runtime env overrides stay highest priority
builder.Configuration.AddEnvironmentVariables();
if (args.Length > 0)
{
    builder.Configuration.AddCommandLine(args);
}

// Configure Forwarded Headers for reverse proxies (IIS, Nginx, Cloudflare, Docker)
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

// Response compression for optimal network scalability (Brotli & Gzip)
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(new[]
    {
        "application/json",
        "application/javascript",
        "text/css",
        "text/plain"
    });
});

// Suppress Kestrel server header to prevent banner enumeration & enforce max request body size
builder.WebHost.ConfigureKestrel(serverOptions =>
{
    serverOptions.AddServerHeader = false;
    serverOptions.Limits.MaxRequestBodySize = 30 * 1024 * 1024; // 30 MB
});

// Register Phase 10 Rollout Feature Flags
builder.Services.Configure<EventLand.Application.Common.FeatureFlags>(
    builder.Configuration.GetSection(EventLand.Application.Common.FeatureFlags.SectionName));
builder.Services.AddSingleton<EventLand.Application.Common.IFeatureFlagService, EventLand.Application.Common.FeatureFlagService>();

// Configure multipart form body length limit
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 30 * 1024 * 1024; // 30 MB
});

// Add services to the container.
builder.Services.AddControllers()
    .AddApplicationPart(typeof(EventLand.Modules.PayPro.Webhooks.PayProCallbackController).Assembly);
builder.Services.AddEndpointsApiExplorer();
var signalRBuilder = builder.Services.AddSignalR();
var redisConn = builder.Configuration.GetConnectionString("Redis");
if (!string.IsNullOrWhiteSpace(redisConn))
{
    signalRBuilder.AddStackExchangeRedis(redisConn, options =>
    {
        options.Configuration.ChannelPrefix = StackExchange.Redis.RedisChannel.Literal("EventLand_SignalR");
    });
}

// Health checks: liveness and comprehensive readiness dependencies (database, Redis, PayPro)
builder.Services.AddHealthChecks()
    .AddCheck<EventLand.Api.Health.LiveHealthCheck>("liveness", tags: new[] { "live" })
    .AddCheck<EventLand.Api.Health.DatabaseHealthCheck>("database", tags: new[] { "ready" })
    .AddCheck<EventLand.Api.Health.RedisHealthCheck>("redis", tags: new[] { "ready" })
    .AddCheck<EventLand.Api.Health.PayProHealthCheck>("paypro", tags: new[] { "ready" });

// Production-Grade Per-Client-IP Rate Limiting (Partitioned by CF-Connecting-IP / X-Forwarded-For / RemoteIp)
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, _) =>
    {
        context.HttpContext.Response.Headers.Append("Retry-After", "60");

        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            statusCode = 429,
            message = "Too many requests from your IP address. Please slow down and try again shortly.",
            retryAfter = 60
        });
    };

    // Partition key resolver: Cloudflare -> Reverse Proxy XFF -> Direct Remote IP
    static string ResolveClientIp(HttpContext ctx)
    {
        if (ctx.Request.Headers.TryGetValue("CF-Connecting-IP", out var cfIp) && !string.IsNullOrWhiteSpace(cfIp))
            return cfIp.ToString().Trim();

        if (ctx.Request.Headers.TryGetValue("X-Forwarded-For", out var xff) && !string.IsNullOrWhiteSpace(xff))
        {
            var first = xff.ToString().Split(',')[0].Trim();
            if (!string.IsNullOrWhiteSpace(first)) return first;
        }

        return ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown-client";
    }

    // Per-IP rate limiting for authentication (30 attempts/min per IP — stops single-IP credential brute-force)
    options.AddPolicy("login", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"login_{ResolveClientIp(httpContext)}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // Per-IP rate limiting for ticket bookings (30 bookings/min per IP — blocks scalping bots without blocking concurrent buyers)
    options.AddPolicy("booking", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"booking_{ResolveClientIp(httpContext)}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // Per-IP/User rate limiting for seat holds (60 holds/min per IP — prevents seat hoarding)
    options.AddPolicy("hold", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"hold_{ResolveClientIp(httpContext)}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // Per-IP/User rate limiting for media uploads
    options.AddPolicy("upload", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"upload_{ResolveClientIp(httpContext)}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // Per-IP rate limiting for PayPro inbound webhook callback
    options.AddPolicy("paypro-callback", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"paypro_cb_{ResolveClientIp(httpContext)}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 10
            }));

    // Per-IP rate limiting for PayPro return and status verification
    options.AddPolicy("paypro-return", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"paypro_ret_{ResolveClientIp(httpContext)}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 5
            }));

    // Per-User rate limiting for gate check-in validation (partitioned by authenticated UserId
    // rather than IP so multiple gatekeepers on the same venue NAT Wi-Fi don't share a limit)
    options.AddPolicy("gate", httpContext =>
    {
        var userId = httpContext.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                     ?? httpContext.User.FindFirst("sub")?.Value
                     ?? ResolveClientIp(httpContext);
        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"gate_{userId}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
    });

    // General public endpoint rate limiting (60 req/min per IP — for low-sensitivity public reads)
    options.AddPolicy("general", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"general_{ResolveClientIp(httpContext)}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // Global fallback limiter: 300 requests/minute per client IP
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"global_{ResolveClientIp(httpContext)}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 300,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

// Configure Swagger UI
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "EventLand API", Version = "v1" });

    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Description = "JWT Authorization header using the Bearer scheme. Example: \"Authorization: Bearer {token}\"",
        Name = "Authorization",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.ApiKey,
        Scheme = "Bearer"
    });
});

// Register Infrastructure & Application Services (Includes DbContext, Auth, Redis/MemoryCache)
builder.Services.AddInfrastructureServices(builder.Configuration);

// Centralized Authorization Policies — eliminates ad-hoc role string comparisons
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(EventLand.Application.Common.AppPolicies.RequireAdmin, policy =>
        policy.RequireRole("SuperAdmin", "Admin", "superadmin", "admin"));

    options.AddPolicy(EventLand.Application.Common.AppPolicies.RequireSuperAdmin, policy =>
        policy.RequireRole("SuperAdmin", "superadmin"));

    options.AddPolicy(EventLand.Application.Common.AppPolicies.RequireOrganizerOrAdmin, policy =>
        policy.RequireRole("SuperAdmin", "Admin", "Organizer", "superadmin", "admin", "organizer"));

    options.AddPolicy(EventLand.Application.Common.AppPolicies.RequireGatekeeper, policy =>
        policy.RequireRole("SuperAdmin", "Admin", "Organizer", "Gatekeeper", "superadmin", "admin", "organizer", "gatekeeper"));
});

// Register Api-layer notification service so Infrastructure background services can
// push SignalR seat-release events without referencing the Api project directly.
builder.Services.AddSingleton<EventLand.Application.Interfaces.ISeatingNotificationService,
    EventLand.Api.Services.SeatingNotificationService>();

// Configure CORS for Frontend & WebSockets.
// Allowed origins are read from configuration ("Cors:AllowedOrigins") and augmented with local dev origins.
// Credentials are enabled (required for SignalR), so wildcard origins are strictly forbidden.
var configuredOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>() ?? Array.Empty<string>();

var devOrigins = new[]
{
    "http://localhost:5173",
    "https://localhost:5173",
    "http://localhost:5174",
    "https://localhost:5174",
    "http://localhost:4173",
    "https://localhost:4173",
    "http://127.0.0.1:5173",
    "https://127.0.0.1:5173",
    "http://127.0.0.1:5174",
    "https://127.0.0.1:5174"
};

var effectiveOrigins = configuredOrigins.Concat(devOrigins).Distinct().ToArray();

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        policy.SetIsOriginAllowed(origin =>
        {
            if (string.IsNullOrWhiteSpace(origin)) return false;

            // 1. Direct match with configured or dev origins
            if (effectiveOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase)) return true;

            // 2. Allow eventland.pk (*.eventland.pk), Vercel domains (*.vercel.app), localhost, and ngrok tunnels
            try
            {
                var host = new Uri(origin).Host;
                if (host.Equals("eventland.pk", StringComparison.OrdinalIgnoreCase) ||
                    host.EndsWith(".eventland.pk", StringComparison.OrdinalIgnoreCase) ||
                    host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch
            {
                return false;
            }

            return false;
        })
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials()
        .SetPreflightMaxAge(TimeSpan.FromHours(1));
    });
});

var app = builder.Build();

// Forwarded headers must run before any middleware relying on remote IP (rate limiting, logging)
app.UseForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();

// Enable CORS immediately after forwarded headers so ALL requests (including preflights,
// early 404s, and unhandled errors) receive Access-Control headers before hitting downstream pipeline
app.UseCors("AllowFrontend");

// Global Exception Handler & Security Headers
app.UseMiddleware<GlobalExceptionHandlerMiddleware>();
app.UseMiddleware<SecurityHeadersMiddleware>();

app.UseResponseCompression();

app.UseRouting();

// Re-apply CORS in endpoint pipeline to satisfy endpoint-level routing metadata
app.UseCors("AllowFrontend");

// Enable Swagger & Swagger UI only in Development (Served at application root http://localhost:4257/)
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "EventLand API v1");
        c.RoutePrefix = string.Empty;
    });
}

// Serve default index.html and static files from wwwroot
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        // Never cache index.html so users always receive latest deployments immediately
        if (ctx.File.Name.Equals("index.html", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Context.Response.Headers.Append("Cache-Control", "no-cache, no-store, must-revalidate");
            ctx.Context.Response.Headers.Append("Pragma", "no-cache");
            ctx.Context.Response.Headers.Append("Expires", "0");
        }
        else
        {
            // Static assets (hashed js/css bundles, images, QR codes) are cached for 1 year
            ctx.Context.Response.Headers.Append("Cache-Control", "public,max-age=31536000,immutable");
        }
        ctx.Context.Response.Headers.Append("X-Content-Type-Options", "nosniff");

        // Allow cross-origin canvas capture (e.g. E-Ticket PDF export) for static image assets
        var ext = Path.GetExtension(ctx.File.Name);
        if (ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".webp", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".gif", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Context.Response.Headers["Access-Control-Allow-Origin"] = "*";
            ctx.Context.Response.Headers["Vary"] = "Origin";
        }
    }
});

// Health endpoints — mapped before auth so probes work without credentials
app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("live")
});

app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResponseWriter = EventLand.Api.Health.HealthCheckResponseWriter.WriteDetailedJsonResponse
});

app.MapHealthChecks("/health", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResponseWriter = EventLand.Api.Health.HealthCheckResponseWriter.WriteDetailedJsonResponse
});

app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers().RequireCors("AllowFrontend");
app.MapHub<SeatingHub>("/hubs/seating").RequireCors("AllowFrontend");
app.MapHub<SeatingHub>("/hubs/seatstate").RequireCors("AllowFrontend");

// Single-Domain SPA Fallback: Any non-API route returns index.html for client-side routing
app.MapFallbackToFile("index.html");

// Auto-migrate database & seed Super Admin account on startup — wrapped so SQL
// unavailability does not crash the host (e.g. during health probe cold start).
using (var scope = app.Services.CreateScope())
{
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try
    {
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await dbContext.Database.MigrateAsync();
        await DataSeeder.SeedAsync(dbContext);

        var authService = scope.ServiceProvider.GetRequiredService<IAuthService>();
        await authService.EnsureSuperAdminCreatedAsync();

        logger.LogInformation("Database seeding completed successfully.");

        var payProOpts = scope.ServiceProvider
            .GetRequiredService<Microsoft.Extensions.Options.IOptions<EventLand.Application.Common.Models.PayProOptions>>().Value;
        var (payProValid, payProIssues) = payProOpts.ValidateForLive();
        if (!payProValid)
        {
            logger.LogWarning(
                "PayPro Live gateway configuration has missing/invalid settings [{Issues}]. Supply credentials via environment variables (PayPro__*), user-secrets, or appsettings.{Env}.local.json.",
                string.Join(", ", payProIssues),
                app.Environment.EnvironmentName);
        }
        else
        {
            logger.LogInformation("PayPro gateway configured for {Environment} ({BaseUrl}).",
                payProOpts.Environment, payProOpts.GetNormalizedBaseUrl());
        }
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "An error occurred while seeding the database. Application will continue to run.");
    }
}

app.Run();
