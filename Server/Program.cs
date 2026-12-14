using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;

const string issuer = "https://player-auth.services.api.unity.com";
bool migrateSocial = args.Contains("--migrate-social-storage");
bool repairWithdrawals = args.Contains("--repair-withdrawn-data");
bool reviewReports = args.Any(arg => arg is "--moderation-list" or "--moderation-read" or "--moderation-resolve");
var environment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
    ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? Environments.Production;
var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = environment });
if (builder.Environment.IsDevelopment())
    builder.Configuration.AddUserSecrets(typeof(Program).Assembly, optional: true);
builder.Configuration.AddEnvironmentVariables("ASPNETCORE_").AddEnvironmentVariables("DOTNET_").AddEnvironmentVariables();
builder.WebHost.UseKestrel(options => options.Limits.MaxRequestBodySize = 512 * 1024);
builder.Services.AddRouting();
builder.Logging.AddConfiguration(builder.Configuration.GetSection("Logging")).AddSimpleConsole();
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.Services.AddHostFiltering(options =>
{
    var hosts = builder.Configuration["AllowedHosts"];
    options.AllowedHosts = string.IsNullOrWhiteSpace(hosts) && builder.Environment.IsDevelopment()
        ? ["localhost", "127.0.0.1", "[::1]"]
        : (hosts ?? throw new InvalidOperationException("AllowedHosts is required."))
            .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    if (options.AllowedHosts.Count == 0) throw new InvalidOperationException("AllowedHosts is required.");
});
var projectId = Guid.Parse(builder.Configuration["Unity:ProjectId"]
    ?? throw new InvalidOperationException("Unity:ProjectId is required."));

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.IncludeErrorDetails = false;
        options.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
            issuer + "/.well-known/jwks.json", new UnitySigningKeys(), new HttpDocumentRetriever());
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = issuer,
            ValidateIssuerSigningKey = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidAudience = $"upid:{projectId:D}",
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                var player = context.Principal!;
                if (!Guid.TryParse(player.FindFirstValue("project_id"), out var tokenProject)
                    || tokenProject != projectId || string.IsNullOrWhiteSpace(player.FindFirstValue("sub")))
                    context.Fail("Invalid player or Unity project.");
                return Task.CompletedTask;
            }
        };
    });
builder.Services.AddAuthorization();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
    options.ForwardLimit = 1;
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        if (!context.Request.Path.StartsWithSegments("/api")) return RateLimitPartition.GetNoLimiter("other");
        string? player = context.User.FindFirstValue("sub");
        if (player == null) return RateLimitPartition.GetFixedWindowLimiter("anonymous:" + context.Connection.RemoteIpAddress, _ => new()
        { PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
        bool costly = context.Request.Path.StartsWithSegments("/api/planets/shop/google") ||
            context.Request.Path.StartsWithSegments("/api/planets/social/reports");
        bool write = !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method);
        string bucket = costly ? "restricted" : write ? "write" : "read";
        return RateLimitPartition.GetFixedWindowLimiter(bucket + ":" + player, _ => new()
        { PermitLimit = costly ? 20 : write ? 120 : 360, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    });
});
builder.Services.AddSingleton<DevicePush>();
builder.Services.AddHostedService(services => services.GetRequiredService<DevicePush>());
builder.Services.AddSingleton<ShopRefunds>();
builder.Services.AddHostedService(services => services.GetRequiredService<ShopRefunds>());
builder.Services.AddSingleton<SocialEncryption>();
builder.Services.AddSingleton(new ShopProducts(builder.Configuration));
builder.Services.AddSingleton<PlayShopAvailability>();
builder.Services.AddDataProtection();
builder.Services.AddHttpClient("Google");
builder.Services.AddHttpClient("PlayBilling", c => c.Timeout = TimeSpan.FromSeconds(8)).RemoveAllLoggers();
builder.Services.AddHttpClient("PlayerAuth", c => c.Timeout = TimeSpan.FromSeconds(8)).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient("Friends", c => { c.BaseAddress = new Uri("https://social.services.api.unity.com/"); c.Timeout = TimeSpan.FromSeconds(8); })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton(_ => Npgsql.NpgsqlDataSource.Create(
    builder.Configuration.GetConnectionString("Planets")
    ?? throw new InvalidOperationException("ConnectionStrings:Planets is required.")));
var app = builder.Build();
app.UseHostFiltering();
app.UseForwardedHeaders();
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
        context.Response.Headers.CacheControl = "no-store";
    await next();
});
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    try { await next(); }
    catch (HttpRequestException) when (!context.Response.HasStarted)
    { context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable; }
    catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested && !context.Response.HasStarted)
    { context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable; }
});
app.MapGoogleDesktopLogin();
await app.MapPlanetsAsync();
await app.MapSocialAsync(migrateSocial);
await app.MapShopAsync();
await app.MapPlanetFavoritesAsync();
await DevicePush.MapAsync(app);
if (migrateSocial) return;
await app.MapAccountDeletion(projectId);
if (repairWithdrawals)
{
    var data = app.Services.GetRequiredService<Npgsql.NpgsqlDataSource>();
    app.Logger.LogInformation("Repaired local data for {Count} withdrawn accounts",
        await AccountDeletion.RepairWithdrawnData(data, CancellationToken.None));
    return;
}
if (reviewReports)
{
    await Social.ReviewReports(app.Services.GetRequiredService<Npgsql.NpgsqlDataSource>(),
        app.Services.GetRequiredService<SocialEncryption>(), args);
    return;
}
app.MapPost("/api/auth/login", async (ClaimsPrincipal player, Npgsql.NpgsqlDataSource db, SocialEncryption encryption, CancellationToken ct) =>
{
    var profile = await Social.EnsureProfile(db, player.FindFirstValue("sub")!, ct);
    return Results.Ok(new { profile.PlayerId, profile.Handle, profile.NeedsHandle, cacheKey = encryption.CacheKey(profile.PlayerId),
        adFreeSeconds = await AdFreeShop.Remaining(db, profile.PlayerId, ct),
        ownedDecorations = await AdFreeShop.OwnedDecorations(db, profile.PlayerId, ct) });
}).RequireAuthorization();
app.Run();
