using System.Text;
using System.Text.Json.Serialization;
using Api.Data;
using Api.Hubs;
using Api.Services;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.IdentityModel.Tokens;

// Commande d'administration : dotnet run -- reset-password <email> (pas de serveur web).
if (args is ["reset-password", var resetEmail])
    return await AdminCommands.ResetPassword(resetEmail);
// dotnet run -- delete-account <email> : supprime un compte (de test) après confirmation.
if (args is ["delete-account", var deleteEmail])
    return await AdminCommands.DeleteAccount(deleteEmail);

var builder = WebApplication.CreateBuilder(args);

// Render fournit le port d'écoute dans PORT.
if (Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } port)
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

var jwt = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
if (jwt.Key.Length < 32) throw new InvalidOperationException("Jwt:Key doit contenir au moins 32 caractères (variable Jwt__Key).");
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection("Jwt"));

// Database:Provider=InMemory : mode démo sans PostgreSQL (données perdues à l'arrêt).
if (builder.Configuration["Database:Provider"] == "InMemory")
    builder.Services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase("duelyst"));
else
    builder.Services.AddDbContext<AppDbContext>(o =>
        o.UseNpgsql(builder.Configuration.GetConnectionString("Default")).UseSnakeCaseNamingConvention());

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
            NameClaimType = "name",
        };
        // SignalR (WebSocket) transmet le jeton en query string.
        o.Events = new JwtBearerEvents
        {
            OnMessageReceived = ctx =>
            {
                var token = ctx.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                    ctx.Token = token;
                return Task.CompletedTask;
            },
            // Appareils connectés : enregistre le jeton, refuse ceux révoqués (absent en maintenance : base non touchée).
            OnTokenValidated = async ctx =>
            {
                if (ctx.HttpContext.RequestServices.GetService<SessionTracker>() is not { } tracker) return;
                var (raw, expires) = ctx.SecurityToken switch
                {
                    Microsoft.IdentityModel.JsonWebTokens.JsonWebToken j => (j.EncodedToken, j.ValidTo),
                    System.IdentityModel.Tokens.Jwt.JwtSecurityToken t => (t.RawData, t.ValidTo),
                    _ => (null, default),
                };
                if (raw is null || !Guid.TryParse(ctx.Principal?.FindFirst("sub")?.Value, out var userId)) return;
                var sid = await tracker.TouchAsync(raw, userId, expires, jwt.LifetimeDays, ctx.Request.Headers.UserAgent.ToString());
                if (sid is null) ctx.Fail("Session révoquée.");
                else ctx.HttpContext.Items[SessionTracker.ItemKey] = sid.Value;
            },
        };
    });
builder.Services.AddAuthorization();

builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
// Client Electron : jeton Bearer, pas de cookie → toute origine acceptée.
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddHttpClient("ddragon", c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHttpClient("keepawake", c => c.Timeout = TimeSpan.FromSeconds(30));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<SeriesLocks>();
builder.Services.AddSingleton<ActiveSeries>();
builder.Services.AddSingleton<ReferenceDataService>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<LauncherReleaseService>();
builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.Configure<MailOptions>(builder.Configuration.GetSection("Mail"));
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddScoped<ISeriesNotifier, SeriesNotifier>();
builder.Services.AddScoped<SeriesService>();
builder.Services.Configure<CapsuleOptions>(builder.Configuration.GetSection("Capsules"));
builder.Services.Configure<VapidOptions>(builder.Configuration.GetSection("Capsules:Vapid"));
builder.Services.AddSingleton<CapsuleCatalogService>();
builder.Services.AddSingleton<CapsuleLocks>();
builder.Services.AddSingleton<PushService>();
builder.Services.AddScoped<CapsuleService>();
builder.Services.AddSingleton<RotationService>();
builder.Services.AddScoped<RelicSocialService>();
builder.Services.Configure<BattleOptions>(builder.Configuration.GetSection("Battles"));
builder.Services.AddScoped<BattleService>();
// Render termine TLS sur son proxy : l'adresse client vient du dernier saut de X-Forwarded-For (non falsifiable par le client).
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 1;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});

// Limitation de débit : force brute sur la connexion, rafales sur les écritures des reliques, plafond global par IP.
var rateLimit = builder.Configuration.GetValue("RateLimit:Enabled", true);
builder.Services.AddRateLimiter(o =>
{
    static string Ip(HttpContext c) => c.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    static string UserOrIp(HttpContext c) => c.User.FindFirst("sub")?.Value ?? Ip(c);
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = async (ctx, ct) =>
        await ctx.HttpContext.Response.WriteAsJsonAsync(new { error = "Trop de requêtes, réessaie dans un instant." }, ct);
    o.AddPolicy(RateLimits.Auth, c => !rateLimit ? RateLimitPartition.GetNoLimiter("off")
        : RateLimitPartition.GetFixedWindowLimiter(Ip(c), _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy(RateLimits.RelicWrite, c => !rateLimit ? RateLimitPartition.GetNoLimiter("off")
        : RateLimitPartition.GetSlidingWindowLimiter(UserOrIp(c), _ => new SlidingWindowRateLimiterOptions { PermitLimit = 40, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6 }));
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(c => !rateLimit || !c.Request.Path.StartsWithSegments("/api")
        ? RateLimitPartition.GetNoLimiter("off")
        : RateLimitPartition.GetFixedWindowLimiter(Ip(c), _ => new FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1) }));
});

// Ancien hébergement après la bascule vers le VPS : plus aucune écriture en base (voir MovedHosting).
// Nouveau serveur tant que la copie des données n'est pas faite : maintenance (retirée par le script de bascule).
var movedTo = MovedHosting.Target(builder.Configuration);
var maintenance = movedTo is null && MovedHosting.Maintenance(builder.Configuration);
var writers = movedTo is null && !maintenance;

if (writers) builder.Services.AddSingleton<SessionTracker>();
builder.Services.AddHostedService<ReferenceDataLoader>();
if (builder.Configuration.GetValue("Capsules:LoadCatalog", true))
    builder.Services.AddHostedService<CapsuleCatalogLoader>();
if (writers)
    builder.Services.AddHostedService<CapsuleNotifier>();
builder.Services.AddHostedService<KeepAwake>();
if (writers && builder.Configuration.GetValue("Game:EnableTicker", true))
    builder.Services.AddHostedService<ArbitrationTicker>();

var app = builder.Build();

// V1 : migrations appliquées au démarrage (pas de tâche dédiée sur le plan gratuit).
// En maintenance ou déménagé, la base n'est pas touchée : le serveur répond même si elle est injoignable
// (quota Neon épuisé, copie en cours sur le VPS).
if (writers)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (db.Database.IsRelational())
    {
        db.Database.Migrate();
        OutageApology.GrantOnce(db, builder.Configuration, app.Logger);
        // Abonnés « préviens-moi du retour » de la maintenance : notifiés une fois le serveur prêt.
        app.Lifetime.ApplicationStarted.Register(() => _ = WakeNotify.SendAllAsync(app.Services));
    }
    else db.Database.EnsureCreated();
}

app.UseForwardedHeaders();
// Reliques sur leur propre site (reliques.azukiro.fr) : la PWA y est servie à la racine.
// Ordre : réécriture vers /reliques d'abord, pour que la maintenance reconnaisse la PWA et la laisse servie.
var reliquesUrl = ReliquesSite.Url(builder.Configuration);
if (movedTo is null && reliquesUrl is not null) app.UseReliquesSite(reliquesUrl);
if (movedTo is not null) app.UseMovedHosting(movedTo, reliquesUrl);
else if (maintenance)
{
    // Sur le site des reliques, la PWA peut s'abonner pour être prévenue du retour (clé VAPID dans le 503).
    if (reliquesUrl is not null) app.UseWakeSubscribe();
    app.UseMaintenance(reliquesUrl, reliquesUrl is null ? null : builder.Configuration["Capsules:Vapid:PublicKey"]);
}

// En-têtes de sécurité ; CSP stricte sur la page des reliques (aucun script en ligne, ressources limitées).
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h.XContentTypeOptions = "nosniff";
    h.XFrameOptions = "DENY";
    h["Referrer-Policy"] = "strict-origin-when-cross-origin";
    if (ctx.Request.Path.StartsWithSegments("/reliques"))
        h.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; "
            + "font-src https://fonts.gstatic.com; img-src 'self' data: https://ddragon.leagueoflegends.com https://raw.communitydragon.org; "
            + "connect-src 'self' https://ddragon.leagueoflegends.com https://raw.communitydragon.org; manifest-src 'self'; worker-src 'self'; "
            + "base-uri 'none'; form-action 'self'; frame-ancestors 'none'; object-src 'none'";
    await next();
});

app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (AppException e)
    {
        ctx.Response.StatusCode = e.Status;
        await ctx.Response.WriteAsJsonAsync(new { error = e.Message });
    }
    catch (DbUpdateConcurrencyException)
    {
        // Deux requêtes ont modifié le même portefeuille : la seconde est rejetée, rien n'est dépensé deux fois.
        ctx.Response.StatusCode = StatusCodes.Status409Conflict;
        await ctx.Response.WriteAsJsonAsync(new { error = "Action simultanée détectée, réessaie." });
    }
});

// Ancien chemin public des reliques (ex-capsules) : liens et PWA déjà installées.
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/capsules", out var rest))
    {
        ctx.Response.Redirect($"/reliques{(rest.HasValue ? rest.Value : "/")}{ctx.Request.QueryString}", permanent: true);
        return;
    }
    await next();
});

// Page vitrine (wwwroot/index.html) servie à la racine.
app.UseDefaultFiles();
app.UseStaticFiles();
// Flux de mise à jour du launcher (latest.yml, installeur, blockmap) embarqué dans l'image.
var launcher = app.Services.GetRequiredService<LauncherReleaseService>();
if (Directory.Exists(launcher.UpdatesPath))
{
    var types = new FileExtensionContentTypeProvider();
    types.Mappings[".yml"] = "text/yaml";
    types.Mappings[".blockmap"] = "application/octet-stream";
    app.UseStaticFiles(new StaticFileOptions
    {
        RequestPath = "/updates",
        FileProvider = new PhysicalFileProvider(launcher.UpdatesPath),
        ContentTypeProvider = types,
        // latest.yml change à chaque version : jamais servi depuis un cache.
        OnPrepareResponse = ctx => { if (ctx.File.Name == "latest.yml") ctx.Context.Response.Headers.CacheControl = "no-cache"; },
    });
}
app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok", time = DateTimeOffset.UtcNow }));
// Build déployé (version.txt écrit par le Dockerfile, « dev » en local) et commit (fourni par Render, ou gravé
// dans l'image par la CI via GIT_COMMIT pour le VPS).
var buildFile = Path.Combine(AppContext.BaseDirectory, "version.txt");
var build = File.Exists(buildFile) ? File.ReadAllText(buildFile).Trim() : "dev";
var commit = (Environment.GetEnvironmentVariable("RENDER_GIT_COMMIT") ?? Environment.GetEnvironmentVariable("GIT_COMMIT"))
    is { Length: >= 7 } sha ? sha[..7] : null;
app.MapGet("/api/v1/version", (HttpContext ctx) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    return Results.Ok(new { version = build, commit });
});
// Téléchargement du launcher depuis la page vitrine.
app.MapGet("/download", (LauncherReleaseService releases) =>
    releases.GetLatest() is { } l ? Results.Redirect($"/updates/{Uri.EscapeDataString(l.FileName)}") : Results.NotFound(new { error = "Aucun installeur disponible." }));
app.MapGet("/download/latest", (LauncherReleaseService releases) =>
    releases.GetLatest() is { } l ? Results.Ok(new { l.Version, l.Size, l.PublishedAt }) : Results.NotFound());
app.MapControllers();
app.MapHub<SeriesHub>("/hubs/series");

app.Run();
return 0;

public partial class Program;
