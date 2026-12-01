using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Api.Dtos;
using Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public class PasswordResetTests
{
    private sealed class FakeMail : IEmailSender
    {
        public readonly ConcurrentQueue<(string To, string Text)> Sent = new();
        public Task SendAsync(string to, string subject, string text, string html, CancellationToken ct = default)
        {
            Sent.Enqueue((to, text));
            return Task.CompletedTask;
        }
    }

    private static (ApiFactory Factory, HttpClient Http, FakeMail Mail) Setup()
    {
        var mail = new FakeMail();
        var factory = new ApiFactory();
        var http = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IEmailSender>();
            s.AddSingleton<IEmailSender>(mail);
        })).CreateClient();
        return (factory, http, mail);
    }

    private static async Task<string> WaitForToken(FakeMail mail)
    {
        for (var i = 0; i < 50 && mail.Sent.IsEmpty; i++) await Task.Delay(20);
        Assert.True(mail.Sent.TryDequeue(out var m));
        return Regex.Match(m.Text, @"\?reset=([\w-]+)").Groups[1].Value;
    }

    [Fact]
    public async Task Forgot_then_reset_changes_the_password_once()
    {
        var (factory, http, mail) = Setup();
        await using var _ = factory;
        (await http.PostAsJsonAsync("/api/v1/auth/register", new { email = "ahri@test.fr", password = "ancienmdp1", displayName = "ahri" })).EnsureSuccessStatusCode();

        (await http.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email = " AHRI@test.fr " })).EnsureSuccessStatusCode();
        var token = await WaitForToken(mail);
        Assert.NotEmpty(token);

        var reset = await http.PostAsJsonAsync("/api/v1/auth/reset-password", new { token, password = "nouveaumdp1" });
        reset.EnsureSuccessStatusCode();
        Assert.False(string.IsNullOrEmpty((await reset.Content.ReadFromJsonAsync<AuthResponse>())!.Token));

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/api/v1/auth/login", new { email = "ahri@test.fr", password = "ancienmdp1" })).StatusCode);
        (await http.PostAsJsonAsync("/api/v1/auth/login", new { email = "ahri@test.fr", password = "nouveaumdp1" })).EnsureSuccessStatusCode();
        // Jeton à usage unique.
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/v1/auth/reset-password", new { token, password = "encoreunautre" })).StatusCode);
    }

    [Fact]
    public async Task Unknown_email_gets_the_same_answer_and_no_mail()
    {
        var (factory, http, mail) = Setup();
        await using var _ = factory;
        var res = await http.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email = "personne@test.fr" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        await Task.Delay(100);
        Assert.Empty(mail.Sent);
    }

    [Fact]
    public async Task Expired_or_forged_tokens_are_rejected()
    {
        var (factory, http, mail) = Setup();
        await using var _ = factory;
        (await http.PostAsJsonAsync("/api/v1/auth/register", new { email = "yasuo@test.fr", password = "ancienmdp1", displayName = "yasuo" })).EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email = "yasuo@test.fr" })).EnsureSuccessStatusCode();
        var token = await WaitForToken(mail);

        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/v1/auth/reset-password", new { token = "faux", password = "nouveaumdp1" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/v1/auth/reset-password", new { token, password = "court" })).StatusCode);
        factory.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/v1/auth/reset-password", new { token, password = "nouveaumdp1" })).StatusCode);
    }

    [Fact]
    public void Reset_link_never_trusts_the_host_header_in_production()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        var env = new FakeEnv { EnvironmentName = "Production" };
        var req = new Microsoft.AspNetCore.Http.DefaultHttpContext().Request;
        req.Scheme = "https"; req.Host = new Microsoft.AspNetCore.Http.HostString("evil.example");
        Assert.Null(ResetTokens.PageUrl(config, env, req));

        var withSite = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Hosting:ReliquesUrl"] = "https://reliques.azukiro.fr/" }).Build();
        Assert.Equal("https://reliques.azukiro.fr/", ResetTokens.PageUrl(withSite, env, req));
    }

    private sealed class FakeEnv : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "";
        public string ApplicationName { get; set; } = "";
        public string WebRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = null!;
        public string ContentRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}
