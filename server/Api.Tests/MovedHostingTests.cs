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
        Assert.Contains("Duelyst change d'adresse", html);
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
        var html = await _maintenance.CreateClient().GetStringAsync("/reliques/");
        Assert.Contains("Maintenance en cours", html);
        Assert.Contains("http-equiv=\"refresh\"", html);
    }

    [Fact]
    public async Task Without_the_flag_the_site_is_normal()
    {
        var res = await _factory.CreateClient().GetAsync("/api/v1/version");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }
}
