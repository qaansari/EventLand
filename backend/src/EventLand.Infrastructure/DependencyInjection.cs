namespace EventLand.Infrastructure;

using System.Net.Http;
using System.Text;
using EventLand.Application.Common.Interfaces;
using EventLand.Application.Interfaces;
using EventLand.Application.Services;
using EventLand.Domain.Entities;
using EventLand.Infrastructure.Common;
using EventLand.Infrastructure.Persistence;
using EventLand.Infrastructure.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Polly;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructureServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");

        // SQL Server DbContext with resilience & query splitting
        services.AddDbContext<ApplicationDbContext>(options =>
        {
            options.ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
            options.UseSqlServer(
                connectionString,
                sqlServerOptions =>
                {
                    sqlServerOptions.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
                    sqlServerOptions.EnableRetryOnFailure(
                        maxRetryCount: 5,
                        maxRetryDelay: TimeSpan.FromSeconds(15),
                        errorNumbersToAdd: null);
                });
        });

        services.AddScoped<IApplicationDbContext>(
            provider => provider.GetRequiredService<ApplicationDbContext>());

        // In-Memory & Redis Caching
        services.AddMemoryCache();

        var redisConnectionString = configuration.GetConnectionString("Redis") ?? "localhost:6379";
        services.AddStackExchangeRedisCache(options =>
        {
            var configOptions = StackExchange.Redis.ConfigurationOptions.Parse(redisConnectionString);
            configOptions.ConnectTimeout = 300;
            configOptions.SyncTimeout = 300;
            configOptions.AsyncTimeout = 300;
            configOptions.AbortOnConnectFail = false;
            configOptions.ConnectRetry = 1;

            options.ConfigurationOptions = configOptions;
            options.InstanceName = "EventLand:";
        });

        services.AddSingleton<ICacheService, RedisCacheService>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<EventLand.Application.Common.EventLandTelemetry>();
        services.AddSingleton<IGateQrSignatureService, GateQrSignatureService>();

        // Background job: expire pending bookings whose 30-minute direct bank transfer hold window has elapsed (every 60s)
        services.AddHostedService<PendingBookingExpiryService>();

        // Auth & Security
        services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
        services.AddScoped<IJwtTokenGenerator, JwtTokenGenerator>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IAdminService, AdminService>();

        // JWT Authentication registration
        var secretKey = configuration["Jwt:SecretKey"];
        if (string.IsNullOrWhiteSpace(secretKey) || Encoding.UTF8.GetByteCount(secretKey) < 32)
            throw new InvalidOperationException(
                "Configuration 'Jwt:SecretKey' is missing or too short. Provide a secret of at least 32 bytes " +
                "via user-secrets or the Jwt__SecretKey environment variable.");

        var issuer = configuration["Jwt:Issuer"] ?? "EventLandApi";
        var audience = configuration["Jwt:Audience"] ?? "EventLandClients";

        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer(options =>
        {
            var isDevelopment = string.Equals(
                configuration["ASPNETCORE_ENVIRONMENT"],
                "Development",
                StringComparison.OrdinalIgnoreCase);

            options.RequireHttpsMetadata = !isDevelopment;
            options.SaveToken = true;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey)),
                ValidateIssuer = true,
                ValidIssuer = issuer,
                ValidateAudience = true,
                ValidAudience = audience,
                ClockSkew = TimeSpan.Zero
            };

            // Enable JWT token authentication over SignalR WebSockets (passed via ?access_token=)
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    var accessToken = context.Request.Query["access_token"];
                    var path = context.HttpContext.Request.Path;
                    if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
                    {
                        context.Token = accessToken;
                    }
                    return Task.CompletedTask;
                }
            };
        });

        // Application public services
        services.AddScoped<IEventService, EventService>();
        services.AddScoped<IBookingService, BookingService>();
        services.AddScoped<IArtistService, ArtistService>();
        services.AddScoped<IBankAccountService, BankAccountService>();
        services.AddScoped<INotificationService, NotificationService>();

        // Payment Gateway & Fee Services (PayPro Pakistan V2 Module)
        services.AddScoped<EventLand.Modules.PayPro.Persistence.IPayProDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
        services.AddScoped<EventLand.Modules.PayPro.Services.IPayProOrderPaidHandler, PayProBookingPaidHandler>();
        EventLand.Modules.PayPro.Extensions.PayProServiceCollectionExtensions.AddPayProModule(services, configuration);

        services.Configure<EventLand.Application.Common.Models.PayProOptions>(
            configuration.GetSection(EventLand.Application.Common.Models.PayProOptions.SectionName));

        services.AddScoped<IPaymentFeeService, PaymentFeeService>();

        services.AddHttpClient<IPayProClient, PayProClient>((sp, client) =>
        {
            var payProOptions = sp.GetRequiredService<IOptions<EventLand.Application.Common.Models.PayProOptions>>().Value;
            if (Uri.TryCreate(payProOptions.GetNormalizedBaseUrl(), UriKind.Absolute, out var baseUri))
            {
                client.BaseAddress = baseUri;
            }
            client.Timeout = TimeSpan.FromSeconds(25);
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(10)
        })
        .AddResilienceHandler("paypro-client-resilience", builder =>
        {
            builder.AddTimeout(TimeSpan.FromSeconds(15));
            builder.AddRetry(new HttpRetryStrategyOptions
            {
                MaxRetryAttempts = 3,
                Delay = TimeSpan.FromSeconds(1),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = args =>
                {
                    if (args.Outcome.Exception is HttpRequestException || args.Outcome.Exception is TimeoutException)
                        return ValueTask.FromResult(true);

                    if (args.Outcome.Result != null)
                    {
                        var status = (int)args.Outcome.Result.StatusCode;
                        return ValueTask.FromResult(status >= 500 || status == 408);
                    }

                    return ValueTask.FromResult(false);
                }
            });
            builder.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
            {
                FailureRatio = 0.5,
                SamplingDuration = TimeSpan.FromSeconds(30),
                MinimumThroughput = 5,
                BreakDuration = TimeSpan.FromSeconds(15)
            });
        });

        services.AddScoped<IPayProService, PayProService>();

        // Cloudflare Turnstile / CAPTCHA Verification Service
        services.Configure<EventLand.Application.Common.Models.CaptchaOptions>(
            configuration.GetSection(EventLand.Application.Common.Models.CaptchaOptions.SectionName));

        services.AddHttpClient<ICaptchaService, TurnstileService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
        });

        // Facebook Graph API HttpClient (used by AuthService for token verification)
        services.AddHttpClient("FacebookGraph", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
        });

        return services;
    }
}
