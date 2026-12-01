using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Api.Dtos;
using Api.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public class SessionTests
{
    private const string ChromeWindows = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    private const string SafariIphone = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1";
    private const string Electron = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) duelyst/1.4.0 Chrome/130.0.0.0 Electron/33.2.0 Safari/537.36";

    [Theory]
    [InlineData(ChromeWindows, "Chrome · Windows")]
    [InlineData(SafariIphone, "Safari · iPhone")]
    [InlineData(Electron, "App Duelyst · Windows")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0", "Edge · Windows")]
    [InlineData("Mozilla/5.0 (Android 14; Mobile; rv:133.0) Gecko/133.0 Firefox/133.0", "Firefox · Android")]
    [InlineData("", "Appareil inconnu")]
    public void Labels_are_readable(string ua, string label) => Assert.Equal(label, DeviceLabel.From(ua));

    private static HttpClient Client(ApiFactory f, string ua, string? token = null)
    {
        var http = f.CreateClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd(ua);
        if (token is not null) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    private static async Task<string> Login(ApiFactory f, string ua)
    {
        var res = await Client(f, ua).PostAsJsonAsync("/api/v1/auth/login", new { email = "lux@test.fr", password = "password123" });
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<AuthResponse>())!.Token;
    }

    [Fact]
    public async Task Devices_are_listed_and_can_be_revoked()
    {
        await using var f = new ApiFactory();
        (await f.CreateClient().PostAsJsonAsync("/api/v1/auth/register", new { email = "lux@test.fr", password = "password123", displayName = "lux" })).EnsureSuccessStatusCode();
        var pc = Client(f, ChromeWindows, await Login(f, ChromeWindows));
        var phone = Client(f, SafariIphone, await Login(f, SafariIphone));
        (await phone.GetAsync("/api/v1/me")).EnsureSuccessStatusCode();

        var devices = await pc.GetFromJsonAsync<List<DeviceDto>>("/api/v1/me/devices");
        Assert.Equal(2, devices!.Count);
        Assert.True(devices[0].Current);
        Assert.Equal("Chrome · Windows", devices[0].Label);
        Assert.Equal("Safari · iPhone", devices[1].Label);

        // Le PC déconnecte le téléphone : effet immédiat.
        Assert.Equal(HttpStatusCode.NoContent, (await pc.DeleteAsync($"/api/v1/me/devices/{devices[1].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.GetAsync("/api/v1/me")).StatusCode);
        Assert.Single((await pc.GetFromJsonAsync<List<DeviceDto>>("/api/v1/me/devices"))!);

        // Déconnexion : le jeton du PC ne sert plus non plus.
        Assert.Equal(HttpStatusCode.NoContent, (await pc.PostAsync("/api/v1/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await pc.GetAsync("/api/v1/me")).StatusCode);
    }

    [Fact]
    public async Task Cannot_revoke_another_players_device()
    {
        await using var f = new ApiFactory();
        var a = await (await f.CreateClient().PostAsJsonAsync("/api/v1/auth/register", new { email = "a@test.fr", password = "password123", displayName = "aaa" })).Content.ReadFromJsonAsync<AuthResponse>();
        var b = await (await f.CreateClient().PostAsJsonAsync("/api/v1/auth/register", new { email = "b@test.fr", password = "password123", displayName = "bbb" })).Content.ReadFromJsonAsync<AuthResponse>();
        var httpA = Client(f, ChromeWindows, a!.Token);
        var httpB = Client(f, ChromeWindows, b!.Token);
        var deviceB = (await httpB.GetFromJsonAsync<List<DeviceDto>>("/api/v1/me/devices"))!.Single();
        Assert.Equal(HttpStatusCode.NotFound, (await httpA.DeleteAsync($"/api/v1/me/devices/{deviceB.Id}")).StatusCode);
        (await httpB.GetAsync("/api/v1/me")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Password_reset_signs_out_every_device_even_unseen_ones()
    {
        var mail = new List<string>();
        await using var f = new ApiFactory();
        var app = f.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IEmailSender>();
            s.AddSingleton<IEmailSender>(new ListMail(mail));
        }));
        var http = app.CreateClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd(ChromeWindows);
        var seen = (await (await http.PostAsJsonAsync("/api/v1/auth/register", new { email = "zed@test.fr", password = "password123", displayName = "zed" })).Content.ReadFromJsonAsync<AuthResponse>())!.Token;
        var unseen = (await (await http.PostAsJsonAsync("/api/v1/auth/login", new { email = "zed@test.fr", password = "password123" })).Content.ReadFromJsonAsync<AuthResponse>())!.Token;
        var withSeen = app.CreateClient();
        withSeen.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", seen);
        (await withSeen.GetAsync("/api/v1/me")).EnsureSuccessStatusCode();
        await Task.Delay(2100); // dates des jetons à la seconde, marge d'une seconde au reset

        (await http.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email = "zed@test.fr" })).EnsureSuccessStatusCode();
        for (var i = 0; i < 50 && mail.Count == 0; i++) await Task.Delay(20);
        var token = Regex.Match(mail.Single(), @"\?reset=([\w-]+)").Groups[1].Value;
        var fresh = (await (await http.PostAsJsonAsync("/api/v1/auth/reset-password", new { token, password = "nouveaumdp1" })).Content.ReadFromJsonAsync<AuthResponse>())!.Token;

        Assert.Equal(HttpStatusCode.Unauthorized, (await withSeen.GetAsync("/api/v1/me")).StatusCode);
        var withUnseen = app.CreateClient();
        withUnseen.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", unseen);
        Assert.Equal(HttpStatusCode.Unauthorized, (await withUnseen.GetAsync("/api/v1/me")).StatusCode);
        var withFresh = app.CreateClient();
        withFresh.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", fresh);
        (await withFresh.GetAsync("/api/v1/me")).EnsureSuccessStatusCode();
    }

    private sealed class ListMail(List<string> sent) : IEmailSender
    {
        public Task SendAsync(string to, string subject, string text, string html, CancellationToken ct = default)
        {
            lock (sent) sent.Add(text);
            return Task.CompletedTask;
        }
    }
}
