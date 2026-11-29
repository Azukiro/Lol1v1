using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Api.Tests;

/// <summary>Ancien hébergement après la bascule vers le VPS (Hosting__MovedTo).</summary>
public sealed class MovedHostingTests : IClassFixture<ApiFactory>
{
    private const string Target = "https://duelyst.example.test";
    private readonly WebApplicationFactory<Program> _moved;

    public MovedHostingTests(ApiFactory factory) =>
        _moved = factory.WithWebHostBuilder(b => b.UseSetting("Hosting:MovedTo", Target + "/"));

    private HttpClient Client() => _moved.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Fact]
    public async Task Health_still_answers()
    {
        var res = await Client().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Theory]
    [InlineData("/reliques/", "https://duelyst.example.test/reliques/")]
    [InlineData("/reliques/index.html", "https://duelyst.example.test/reliques/")]
    [InlineData("/capsules/", "https://duelyst.example.test/reliques/")]
    [InlineData("/", "https://duelyst.example.test/")]
    public async Task Pages_show_the_new_address(string path, string link)
    {
        var res = await Client().GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/html", res.Content.Headers.ContentType!.MediaType);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains(path.StartsWith("/reliques") || path.StartsWith("/capsules") ? "Reliques change d'adresse" : "Duelyst change d'adresse", html);
        Assert.Contains($"href=\"{link}\"", html);
        Assert.Contains(">duelyst.example.test<", html);
    }

    [Fact]
    public async Task App_files_are_still_served_so_the_pwa_updates()
    {
        var res = await Client().GetAsync("/reliques/app.js");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("movedTo", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Api_refuses_calls_with_the_new_address()
    {
        var res = await Client().PostAsJsonAsync("/api/v1/auth/login", new { email = "a@b.c", password = "x" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal(MovedHosting.Message(Target), (string?)body!["error"]);
        Assert.Contains(Target, (string?)body["error"]);
        Assert.Equal(Target, (string?)body["movedTo"]);
    }

    [Fact]
    public void Background_writers_are_not_started()
    {
        var hosted = _moved.Services.GetServices<IHostedService>().Select(s => s.GetType()).ToList();
        Assert.DoesNotContain(typeof(CapsuleNotifier), hosted);
        Assert.DoesNotContain(typeof(ArbitrationTicker), hosted);
    }
}

/// <summary>Nouveau serveur tant que la copie des données n'est pas faite (Hosting__Maintenance=true).</summary>
public sealed class MaintenanceTests : IClassFixture<ApiFactory>
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly WebApplicationFactory<Program> _maintenance;

    public MaintenanceTests(ApiFactory factory)
    {
        _factory = factory;
        _maintenance = factory.WithWebHostBuilder(b => b.UseSetting("Hosting:Maintenance", "true"));
    }

    [Fact]
    public async Task Api_answers_503_maintenance_and_health_stays_up()
    {
        var http = _maintenance.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/health")).StatusCode);
        var res = await http.GetAsync("/api/v1/version");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonObject>();
        Assert.True((bool?)body!["maintenance"]);
        Assert.Equal(MovedHosting.MaintenanceMessage, (string?)body["error"]);
    }

    [Fact]
    public async Task Pages_show_a_self_refreshing_maintenance_notice()
    {
        var html = await _maintenance.CreateClient().GetStringAsync("/");
        Assert.Contains("Maintenance en cours", html);
        Assert.Contains("http-equiv=\"refresh\"", html);
    }

    [Fact]
    public async Task Reliques_pwa_stays_installable_during_maintenance()
    {
        // La PWA (manifeste + service worker) reste servie : l'avis de maintenance est affiché par app.js.
        var html = await _maintenance.CreateClient().GetStringAsync("/reliques/");
        Assert.Contains("manifest.webmanifest", html);
        Assert.DoesNotContain("Maintenance en cours", html);
    }

    [Fact]
    public async Task Reliques_site_root_serves_the_pwa_in_maintenance_with_its_url()
    {
        using var site = _maintenance.WithWebHostBuilder(b => b.UseSetting("Hosting:ReliquesUrl", "https://reliques.example.test"));
        var http = site.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://reliques.example.test") });
        Assert.Contains("manifest.webmanifest", await http.GetStringAsync("/"));
        var body = await (await http.GetAsync("/api/v1/version")).Content.ReadFromJsonAsync<JsonObject>();
        Assert.True((bool?)body!["maintenance"]);
        Assert.Equal("https://reliques.example.test/", (string?)body["reliquesUrl"]);
    }

    [Fact]
    public async Task Starts_without_a_reachable_database()
    {
        // Base injoignable (quota Neon épuisé) : en maintenance le serveur ne la touche pas et répond quand même.
        using var unreachable = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("Jwt:Key", "test-key-0123456789-0123456789-0123456789");
            b.UseSetting("ConnectionStrings:Default", "Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x;Timeout=2");
            b.UseSetting("Game:LoadDataDragon", "false");
            b.UseSetting("Capsules:LoadCatalog", "false");
            b.UseSetting("Hosting:Maintenance", "true");
        });
        var res = await unreachable.CreateClient().GetAsync("/api/v1/version");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
    }

    [Fact]
    public async Task Without_the_flag_the_site_is_normal()
    {
        var res = await _factory.CreateClient().GetAsync("/api/v1/version");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }
}

/// <summary>Reliques sur leur propre domaine (Hosting__ReliquesUrl), servies par la même API.</summary>
public sealed class ReliquesSiteTests : IClassFixture<ApiFactory>
{
    private const string Reliques = "https://reliques.example.test";
    private readonly WebApplicationFactory<Program> _site;

    public ReliquesSiteTests(ApiFactory factory) =>
        _site = factory.WithWebHostBuilder(b => b.UseSetting("Hosting:ReliquesUrl", Reliques + "/"));

    private HttpClient Client(string host)
    {
        var http = _site.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri($"https://{host}") });
        return http;
    }

    [Fact]
    public async Task Reliques_host_serves_the_pwa_at_its_root()
    {
        var http = Client("reliques.example.test");
        var html = await http.GetStringAsync("/");
        Assert.Contains("manifest.webmanifest", html);
        var js = await http.GetAsync("/app.js");
        Assert.Equal(HttpStatusCode.OK, js.StatusCode);
        Assert.Contains("readNotice", await js.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Reliques_host_shares_the_api()
    {
        var res = await Client("reliques.example.test").GetAsync("/api/v1/version");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Theory]
    [InlineData("/reliques/?view=arena", "/?view=arena")]
    [InlineData("/capsules/", "/")]
    public async Task Old_paths_on_the_reliques_host_go_to_its_root(string path, string expected)
    {
        var res = await Client("reliques.example.test").GetAsync(path);
        Assert.Equal(HttpStatusCode.MovedPermanently, res.StatusCode);
        Assert.Equal(expected, res.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Duelyst_host_sends_reliques_to_their_own_site()
    {
        var res = await Client("duelyst.example.test").GetAsync("/reliques/?replay=abc");
        Assert.Equal(HttpStatusCode.MovedPermanently, res.StatusCode);
        Assert.Equal(Reliques + "/?replay=abc", res.Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.OK, (await Client("duelyst.example.test").GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Moved_notice_links_to_the_reliques_site()
    {
        using var moved = _site.WithWebHostBuilder(b => b.UseSetting("Hosting:MovedTo", "https://duelyst.example.test"));
        var http = moved.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var body = await (await http.GetAsync("/api/v1/version")).Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal(Reliques + "/", (string?)body!["reliquesUrl"]);
        Assert.Contains($"href=\"{Reliques}/\"", await http.GetStringAsync("/reliques/"));
    }
}

/// <summary>« Préviens-moi du retour » pendant la maintenance, sur le site des reliques.</summary>
public sealed class WakeSubscribeTests : IClassFixture<ApiFactory>
{
    private readonly WebApplicationFactory<Program> _site;

    public WakeSubscribeTests(ApiFactory factory) =>
        _site = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Hosting:Maintenance", "true");
            b.UseSetting("Hosting:ReliquesUrl", "https://reliques.example.test");
            b.UseSetting("Capsules:Vapid:PublicKey", "BPublicKeyForTests");
        });

    private HttpClient Client() => _site.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://reliques.example.test") });

    [Fact]
    public async Task Maintenance_body_gives_the_push_key()
    {
        var body = await (await Client().GetAsync("/api/v1/version")).Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("BPublicKeyForTests", (string?)body!["pushKey"]);
    }

    [Theory]
    [InlineData("https://evil.example.com/push/x")]
    [InlineData("http://fcm.googleapis.com/fcm/send/x")]
    public async Task Rejects_foreign_or_insecure_endpoints(string endpoint)
    {
        var res = await Client().PostAsJsonAsync(WakeNotify.SubscribePath, new { endpoint, p256dh = "k", auth = "a" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Valid_subscription_reaches_the_database_step()
    {
        // Base InMemory : le SQL brut échoue, le serveur répond 503 proprement (et non le 503 générique de maintenance).
        var res = await Client().PostAsJsonAsync(WakeNotify.SubscribePath,
            new { endpoint = "https://fcm.googleapis.com/fcm/send/abc", p256dh = "key", auth = "auth" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Null(body!["maintenance"]);
    }
}
