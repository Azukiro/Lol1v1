using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Api.Services;

/// <summary>
/// Envoi d'emails par SMTP (Mail__Host, Mail__Port, Mail__User, Mail__Password, Mail__From).
/// Port 587 avec STARTTLS (le port 465 en TLS implicite n'est pas géré par SmtpClient).
/// </summary>
public sealed class MailOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public string User { get; set; } = "";
    public string Password { get; set; } = "";
    public string From { get; set; } = "";
    public string FromName { get; set; } = "Reliques";
    public bool EnableSsl { get; set; } = true;
    public bool IsConfigured => Host.Length > 0 && From.Length > 0;
}

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string text, string html, CancellationToken ct = default);
}

/// <summary>SMTP si configuré ; sinon l'email est seulement écrit dans les logs (dev, ou oubli de configuration).</summary>
public sealed class SmtpEmailSender(IOptions<MailOptions> options, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string text, string html, CancellationToken ct = default)
    {
        var o = options.Value;
        if (!o.IsConfigured)
        {
            logger.LogWarning("SMTP non configuré (Mail__Host / Mail__From) : email « {Subject} » pour {To} non envoyé.\n{Text}", subject, to, text);
            return;
        }
        using var msg = new MailMessage { From = new MailAddress(o.From, o.FromName), Subject = subject, Body = text, BodyEncoding = Encoding.UTF8, SubjectEncoding = Encoding.UTF8 };
        msg.To.Add(to);
        msg.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(html, Encoding.UTF8, "text/html"));
        using var smtp = new SmtpClient(o.Host, o.Port) { EnableSsl = o.EnableSsl, DeliveryMethod = SmtpDeliveryMethod.Network };
        if (o.User.Length > 0) smtp.Credentials = new NetworkCredential(o.User, o.Password);
        await smtp.SendMailAsync(msg, ct);
    }
}

/// <summary>Jetons de réinitialisation : 32 octets aléatoires dans le lien, seul leur SHA-256 est stocké en base.</summary>
public static class ResetTokens
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    public static string Create() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>
    /// Adresse de la page où choisir le nouveau mot de passe. Jamais déduite de l'en-tête Host en production
    /// (un attaquant ferait pointer le lien vers son site et récupérerait le jeton).
    /// </summary>
    public static string? PageUrl(IConfiguration config, IWebHostEnvironment env, HttpRequest req)
    {
        if (ReliquesSite.Url(config) is { } reliques) return reliques + "/";
        return env.IsProduction() ? null : $"{req.Scheme}://{req.Host}/reliques/";
    }

    public static (string Text, string Html) Email(string displayName, string link)
    {
        var name = WebUtility.HtmlEncode(displayName);
        var href = WebUtility.HtmlEncode(link);
        var text = $"""
            Bonjour {displayName},

            Pour choisir un nouveau mot de passe, ouvre ce lien (valable 1 heure) :
            {link}

            Si tu n'as rien demandé, ignore cet email : ton mot de passe reste le même.
            """;
        var html = $"""
            <div style="font-family:Arial,sans-serif;max-width:480px;margin:auto;color:#1b1f27">
              <h2 style="margin:0 0 16px">Mot de passe oublié</h2>
              <p>Bonjour {name},</p>
              <p>Pour choisir un nouveau mot de passe, clique sur ce bouton. Le lien est valable 1 heure.</p>
              <p style="margin:24px 0"><a href="{href}" style="background:#c8a96a;color:#0a0f16;padding:12px 20px;border-radius:10px;text-decoration:none;font-weight:bold">Choisir un nouveau mot de passe</a></p>
              <p style="color:#667;font-size:13px">Si tu n'as rien demandé, ignore cet email : ton mot de passe reste le même.</p>
            </div>
            """;
        return (text, html);
    }
}
