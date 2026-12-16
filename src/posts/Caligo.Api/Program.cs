using Caligo.Api.Chat;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Caligo.Api.Catalog;
using Caligo.Api.Composition;
using Caligo.Api.Digest;
using Caligo.Api.Lab;
using Caligo.Api.MachineLearning;
using Caligo.Api.Media;
using Caligo.Api.PdfImport;
using Caligo.Api.Radio;
using Caligo.Api.Screenshots;
using Caligo.Api.Services;
using Caligo.Api.Usage;
using Caligo.Api.Meaning;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Media;
using Caligo.Catalog.Infrastructure;
using Caligo.Catalog.Infrastructure.Engine;
using Caligo.Catalog.Infrastructure.Schema;
using Caligo.Posts.Application.Abstractions;
using Caligo.Observability;
using OpenTelemetry.Trace;
using Caligo.Posts.Infrastructure;
using Caligo.Posts.Infrastructure.Identity;
using Caligo.Posts.Infrastructure.Messaging;
using Caligo.Posts.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.AddCaligoTelemetry(
    "caligo-api",
    tracing => tracing
        .AddEntityFrameworkCoreInstrumentation(ef => ef.SetDbStatementForText = builder.Environment.IsDevelopment())
        .AddRedisInstrumentation());

builder.Services.AddHealthChecks()
    .AddNpgSql(
        _ => builder.Configuration.GetConnectionString("DefaultConnection") ?? string.Empty,
        name: "postgres",
        tags: new[] { HealthEndpoints.ReadinessTag })
    .AddRedis(
        _ => builder.Configuration.GetConnectionString("Redis") ?? string.Empty,
        name: "redis",
        tags: new[] { HealthEndpoints.ReadinessTag })
    .AddCheck(
        "kafka",
        new KafkaBrokerHealthCheck(builder.Configuration["Kafka:BootstrapServers"] ?? string.Empty),
        tags: new[] { HealthEndpoints.ReadinessTag });

builder.Services.AddCors(options =>
{
    var allowedOrigins = builder.Configuration.GetValue<string>("Cors:AllowedOrigins") ?? "http://localhost:5173";

    options.AddDefaultPolicy(policy =>
    {
        policy.WithOrigins(allowedOrigins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
              .AllowAnyHeader()
              .AllowAnyMethod()
              .WithExposedHeaders("ETag");
    });
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

    foreach (var network in builder.Configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [])
    {
        var parts = network.Split('/');

        options.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(IPAddress.Parse(parts[0]), int.Parse(parts[1])));
    }
});

var limits = builder.Configuration.GetSection("RateLimiting");

builder.Services.AddRateLimiter(options =>
{
    options.AddFixedWindowLimiter("auth", opt =>
    {
        opt.PermitLimit = limits.GetValue("AuthPermitLimit", 10);
        opt.Window = limits.GetValue("AuthWindow", TimeSpan.FromSeconds(12));
        opt.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
        opt.QueueLimit = 2;
    });

    options.AddPolicy("reads", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limits.GetValue("ReadsPermitLimit", 120),
            Window = limits.GetValue("ReadsWindow", TimeSpan.FromMinutes(1)),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0
        }));

    options.AddPolicy("caligo", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limits.GetValue("CaligoPermitLimit", 30),
            Window = limits.GetValue("CaligoWindow", TimeSpan.FromMinutes(1)),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0
        }));

    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
});

builder.Services.AddPostsInfrastructure(builder.Environment.IsDevelopment());

builder.Services.AddCatalogInfrastructure((provider, catalog) =>
{
    var database = provider.GetRequiredService<DependencyInjection.DatabaseChoice>();

    catalog.Enabled = !catalog.Disabled && database.Provider == DatabaseProvider.Postgres;
    catalog.ConnectionString = database.ConnectionString;
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICatalogViewer, HttpCatalogViewer>();
builder.Services.AddHttpClient<ICaligoEngine, CaligoEngineClient>((provider, http) =>
{
    var engine = provider.GetRequiredService<IOptions<CatalogOptions>>().Value.CaligoEngineUrl;

    if (!string.IsNullOrWhiteSpace(engine))
    {
        http.BaseAddress = new Uri(engine.EndsWith('/') ? engine : engine + "/");
    }

    http.Timeout = Timeout.InfiniteTimeSpan;
});
builder.Services.Configure<MachineLearningOptions>(builder.Configuration.GetSection(MachineLearningOptions.SectionName));
builder.Services.AddHttpClient<MachineLearningClient>((provider, http) =>
{
    var service = provider.GetRequiredService<IOptions<MachineLearningOptions>>().Value.BaseUrl;

    if (!string.IsNullOrWhiteSpace(service))
    {
        http.BaseAddress = new Uri(service.EndsWith('/') ? service : service + "/");
    }

    http.Timeout = Timeout.InfiniteTimeSpan;
});
builder.Services.AddScoped<ILovePredictions>(provider => provider.GetRequiredService<MachineLearningClient>());
builder.Services.AddScoped<MusicSuggestions>();
builder.Services.Configure<MeaningOptions>(builder.Configuration.GetSection(MeaningOptions.SectionName));
builder.Services.AddHttpClient<VectorClient>((provider, http) =>
{
    var service = provider.GetRequiredService<IOptions<MeaningOptions>>().Value.VectorUrl;

    if (!string.IsNullOrWhiteSpace(service))
    {
        http.BaseAddress = new Uri(service.EndsWith('/') ? service : service + "/");
    }

    http.Timeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddScoped<MeaningSearch>();
builder.Services.AddScoped<ISiteContext>(provider => provider.GetRequiredService<MeaningSearch>());
builder.Services.AddHostedService<SiteIndexer>();
builder.Services.AddSingleton<MusicSyncService>();
builder.Services.AddSingleton<IMusicSync>(provider => provider.GetRequiredService<MusicSyncService>());
builder.Services.AddHostedService(provider => provider.GetRequiredService<MusicSyncService>());
builder.Services.AddScoped<IMusicRequesters, IdentityMusicRequesters>();
builder.Services.AddHttpClient<ISpotifyCatalog, Caligo.Catalog.Infrastructure.Music.SpotifyCatalog>(http => http.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHttpClient<IJamendoCatalog, Caligo.Catalog.Infrastructure.Music.JamendoCatalog>(http => http.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHttpClient<IDeezerCatalog, Caligo.Catalog.Infrastructure.Music.DeezerCatalog>(http => http.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHttpClient<Caligo.Catalog.Infrastructure.Music.LastFmPlays>(http => http.Timeout = TimeSpan.FromSeconds(20))
    .RemoveAllLoggers();
builder.Services.AddHttpClient<Caligo.Catalog.Infrastructure.Music.ListenBrainzPlays>(http => http.Timeout = TimeSpan.FromSeconds(20))
    .RemoveAllLoggers();
builder.Services.AddTransient<ISongPlaysSource>(provider =>
    provider.GetRequiredService<Caligo.Catalog.Infrastructure.Music.LastFmPlays>() is { Ready: true } lastFm
        ? lastFm
        : provider.GetRequiredService<Caligo.Catalog.Infrastructure.Music.ListenBrainzPlays>());
builder.Services.AddHostedService<SongFactsService>();
builder.Services.AddHostedService<MusicWorkerService>();
builder.Services.AddHostedService<SubscriptionRenewalService>();
builder.Services.Configure<ChatOptions>(builder.Configuration.GetSection(ChatOptions.SectionName));
builder.Services.AddSingleton<AngelicPool>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<AngelicPool>());
builder.Services.AddSingleton<ChatHub>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<ChatHub>());
builder.Services.AddScoped<ChatProfiles>();
builder.Services.AddScreenshotReading(builder.Configuration);
builder.Services.AddPdfImport();
builder.Services.AddScoped<CaligoAccountImport>();
builder.Services.AddScoped<DemoActivity>();
builder.Services.Configure<DemoOptions>(builder.Configuration.GetSection(DemoOptions.SectionName));
builder.Services.AddHostedService<DemoTrickleService>();
builder.Services.Configure<DigestOptions>(builder.Configuration.GetSection(DigestOptions.SectionName));
builder.Services.AddSingleton<WeeklyDigest>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<WeeklyDigest>());

builder.Services.AddScoped<IBlogAccounts, IdentityBlogAccounts>();
builder.Services.AddScoped<IContentLookup, CatalogContentLookup>();
builder.Services.AddScoped<IAuthorNames, CatalogAuthorNames>();
builder.Services.AddScoped<RadioHistory>();
builder.Services.AddScoped<PlaybackQuality>();
builder.Services.AddScoped<SiteActivityReport>();
builder.Services.AddScoped<LabResults>();

builder.Services.AddOptions<MediaRules>().Configure<IOptions<CatalogOptions>>((media, catalog) =>
    media.Enabled = media.Enabled && catalog.Value.Enabled);

builder.Services.AddSingleton<IPlaybackEventSink>(provider =>
    provider.GetRequiredService<IOptions<KafkaOptions>>().Value.Enabled
        ? ActivatorUtilities.CreateInstance<KafkaPlaybackEvents>(provider)
        : new NullPlaybackEvents());

builder.Services.AddSingleton<IActivityRecorder>(provider =>
    provider.GetRequiredService<IOptions<KafkaOptions>>().Value.Enabled
        ? ActivatorUtilities.CreateInstance<KafkaActivityRecorder>(provider)
        : new NullActivityRecorder());

builder.Services.AddIdentity<ApplicationUser, IdentityRole>()
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddDefaultTokenProviders();

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = builder.Configuration["Jwt:Issuer"],
        ValidAudience = builder.Configuration["Jwt:Audience"],
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(
            builder.Configuration["Jwt:Key"] ?? throw new InvalidOperationException("JWT Key is not configured."))),

        ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },

        ClockSkew = TimeSpan.FromSeconds(30)
    };
});

builder.Services.AddScoped<ITokenService, TokenService>();
builder.Services.AddScoped<IRefreshSessionService, RefreshSessionService>();
builder.Services.AddScoped<UserRoles>();
builder.Services.AddMusicPolicies();

builder.Services.AddControllers();

builder.Services.AddEndpointsApiExplorer();

builder.Services.AddSwaggerGen();

var app = builder.Build();

var signingKeyBytes = Encoding.UTF8.GetByteCount(
    app.Configuration["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is not configured."));

if (signingKeyBytes < 32)
{
    throw new InvalidOperationException(
        "Jwt:Key must be at least 32 bytes (256 bits) for HMAC-SHA256. " +
        $"The configured key is {signingKeyBytes} bytes.");
}

var mediaRules = app.Services.GetRequiredService<MediaRules>();

if (mediaRules.Enabled && Encoding.UTF8.GetByteCount(mediaRules.SigningKey) < MediaRules.MinSigningKeyBytes)
{
    throw new InvalidOperationException(
        $"Media:SigningKey must be at least {MediaRules.MinSigningKeyBytes} bytes when Media:Enabled is true. " +
        "The same key goes to the C VOD server and packager as MEDIA_SIGNING_KEY.");
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;

    headers.Append("X-Frame-Options", "DENY");
    headers.Append("X-Content-Type-Options", "nosniff");
    headers.Append("Referrer-Policy", "strict-origin-when-cross-origin");

    headers.Append("Content-Security-Policy", "default-src 'none'; frame-ancestors 'none'");

    if (!app.Environment.IsDevelopment())
    {
        headers.Append("Strict-Transport-Security", "max-age=31536000; includeSubDomains");
    }

    await next();
});

app.UseForwardedHeaders();

app.UseWebSockets();

app.UseCors();

app.UseRateLimiter();

app.UseAuthentication();

app.UseAuthorization();

app.MapControllers();

app.MapChatSocket();

app.MapCaligoHealthChecks();

using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    var db = services.GetRequiredService<ApplicationDbContext>();

    var database = services.GetRequiredService<DependencyInjection.DatabaseChoice>();

    if (database.Provider == DatabaseProvider.Sqlite)
    {
        db.Database.EnsureCreated();

        if (database.FellBackToSqlite)
        {
            app.Logger.LogWarning(
                "PostgreSQL was configured but could not be reached, so this process is " +
                "running on SQLite at {ConnectionString}. Data will not be shared with " +
                "the PostgreSQL database. Set Database:FallbackToSqlite to false to fail " +
                "instead.", database.ConnectionString);
        }
        else
        {
            app.Logger.LogInformation(
                "Using SQLite at {ConnectionString}. No migrations were applied, the schema " +
                "was created from the model. Configure ConnectionStrings:DefaultConnection " +
                "to use PostgreSQL.", database.ConnectionString);
        }
    }
    else
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                db.Database.Migrate();

                break;
            }
            catch (Exception ex) when (attempt < 5)
            {
                app.Logger.LogWarning(ex, "Database not ready (attempt {Attempt}/5), retrying in 3 seconds...", attempt);

                await Task.Delay(3000);
            }
        }

        services.GetRequiredService<StreamingSchema>().Ensure();
    }

    await SeedData.Initialize(services, services.GetRequiredService<IConfiguration>());
}

if (args.Contains(CaligoAccountImport.Command))
{
    using var importScope = app.Services.CreateScope();

    Console.WriteLine(await importScope.ServiceProvider.GetRequiredService<CaligoAccountImport>().RunAsync());

    return;
}

if (DemoActivity.Requested(args))
{
    using var demoScope = app.Services.CreateScope();

    Console.WriteLine(await demoScope.ServiceProvider.GetRequiredService<DemoActivity>().RunAsync(args));

    return;
}

if (MusicCommands.Requested(args))
{
    using var musicScope = app.Services.CreateScope();

    var (succeeded, message) = await MusicCommands.RunAsync(musicScope.ServiceProvider, args);

    Console.WriteLine(message);
    Environment.ExitCode = succeeded ? 0 : 1;

    return;
}

app.Run();

public partial class Program { }
