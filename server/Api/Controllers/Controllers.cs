using System.Text.Json;
using Api.Data;
using Api.Domain;
using Api.Dtos;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

[ApiController]
[Route("api/v1/auth")]
[Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(RateLimits.Auth)]
public sealed class AuthController(AppDbContext db, IPasswordHasher<User> hasher, TokenService tokens) : ControllerBase
{
    [HttpPost("register")]
    public async Task<ActionResult<AuthResponse>> Register(RegisterRequest req)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        if (!email.Contains('@') || email.Length > 256) throw new AppException("Email invalide.");
        if (req.Password is null || req.Password.Length < 8) throw new AppException("Mot de passe : 8 caractères minimum.");
        var name = req.DisplayName?.Trim() ?? "";
        if (name.Length is < 2 or > 32) throw new AppException("Pseudo : entre 2 et 32 caractères.");
        if (await db.Users.AnyAsync(u => u.Email == email)) throw new AppException("Un compte existe déjà avec cet email.", 409);

        var user = new User { Email = email, DisplayName = name };
        user.PasswordHash = hasher.HashPassword(user, req.Password);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return new AuthResponse(tokens.Create(user), Mapping.ToDto(user));
    }

    [HttpPost("login")]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest req)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        var user = await db.Users.Include(u => u.RiotAccount).FirstOrDefaultAsync(u => u.Email == email);
        if (user is null || hasher.VerifyHashedPassword(user, user.PasswordHash, req.Password) == PasswordVerificationResult.Failed)
            throw new AppException("Email ou mot de passe incorrect.", 401);
        return new AuthResponse(tokens.Create(user), Mapping.ToDto(user));
    }

    /// <summary>
    /// Envoie un lien de réinitialisation. Réponse identique que le compte existe ou non (pas d'énumération des emails),
    /// et l'envoi se fait en arrière-plan pour que le temps de réponse ne trahisse rien non plus.
    /// </summary>
    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest req, [FromServices] IEmailSender mail, [FromServices] TimeProvider clock,
        [FromServices] IConfiguration config, [FromServices] IWebHostEnvironment env, [FromServices] ILogger<AuthController> logger)
    {
        var email = (req.Email ?? "").Trim().ToLowerInvariant();
        if (!email.Contains('@') || email.Length > 256) throw new AppException("Email invalide.");
        var page = ResetTokens.PageUrl(config, env, Request)
            ?? throw new AppException("Réinitialisation indisponible pour le moment.", 503);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email);
        if (user is not null)
        {
            var token = ResetTokens.Create();
            user.PasswordResetHash = ResetTokens.Hash(token);
            user.PasswordResetExpiresAt = clock.GetUtcNow() + ResetTokens.Lifetime;
            await db.SaveChangesAsync();
            var (text, html) = ResetTokens.Email(user.DisplayName, $"{page}?reset={token}");
            _ = Task.Run(async () =>
            {
                try { await mail.SendAsync(user.Email, "Reliques · mot de passe oublié", text, html); }
                catch (Exception e) { logger.LogError(e, "Échec de l'envoi de l'email de réinitialisation."); }
            });
        }
        return Ok(new { sent = true });
    }

    /// <summary>Nouveau mot de passe à partir du jeton reçu par email ; le jeton ne sert qu'une fois. Connecte le joueur.</summary>
    [HttpPost("reset-password")]
    public async Task<ActionResult<AuthResponse>> ResetPassword(ResetPasswordRequest req, [FromServices] TimeProvider clock)
    {
        if (req.Password is null || req.Password.Length < 8) throw new AppException("Mot de passe : 8 caractères minimum.");
        var hash = ResetTokens.Hash(req.Token ?? "");
        var user = string.IsNullOrEmpty(req.Token) ? null
            : await db.Users.Include(u => u.RiotAccount).FirstOrDefaultAsync(u => u.PasswordResetHash == hash);
        if (user is null || user.PasswordResetExpiresAt is not { } expires || expires < clock.GetUtcNow())
            throw new AppException("Lien expiré ou déjà utilisé. Redemande un email.", 400);
        user.PasswordHash = hasher.HashPassword(user, req.Password);
        user.PasswordResetHash = null;
        user.PasswordResetExpiresAt = null;
        // Déconnecte tous les appareils, y compris ceux dont le jeton n'a pas encore été vu par le suivi.
        // Seconde tronquée moins une : le nouveau jeton (exp à la seconde) reste valide.
        var now = DateTimeOffset.UtcNow;
        user.TokensValidAfter = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond)).AddSeconds(-1);
        var sessions = await db.UserSessions.Where(s => s.UserId == user.Id && s.RevokedAt == null).ToListAsync();
        foreach (var s in sessions) s.RevokedAt = clock.GetUtcNow();
        await db.SaveChangesAsync();
        HttpContext.RequestServices.GetService<SessionTracker>()?.Forget(sessions.Select(s => s.Id));
        return new AuthResponse(tokens.Create(user), Mapping.ToDto(user));
    }
}

[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class UsersController(AppDbContext db) : ControllerBase
{
    [HttpGet("me")]
    public async Task<UserDto> Me()
    {
        var user = await db.Users.Include(u => u.RiotAccount).FirstOrDefaultAsync(u => u.Id == User.UserId())
            ?? throw new AppException("Compte introuvable.", 401);
        return Mapping.ToDto(user);
    }

    /// <summary>Appareils connectés au compte (non révoqués), le plus récemment actif d'abord.</summary>
    [HttpGet("me/devices")]
    public async Task<List<DeviceDto>> Devices()
    {
        var current = HttpContext.Items[SessionTracker.ItemKey] as Guid?;
        var list = await db.UserSessions.Where(s => s.UserId == User.UserId() && s.RevokedAt == null).ToListAsync();
        return list.OrderByDescending(s => s.Id == current).ThenByDescending(s => s.LastSeenAt)
            .Select(s => new DeviceDto(s.Id, s.Label, s.CreatedAt, s.LastSeenAt, s.Id == current)).ToList();
    }

    /// <summary>Déconnecte un appareil du compte (effet immédiat).</summary>
    [HttpDelete("me/devices/{id:guid}")]
    public async Task<IActionResult> RevokeDevice(Guid id, [FromServices] TimeProvider clock)
    {
        var session = await db.UserSessions.FirstOrDefaultAsync(s => s.Id == id && s.UserId == User.UserId())
            ?? throw new AppException("Appareil introuvable.", 404);
        session.RevokedAt ??= clock.GetUtcNow();
        await db.SaveChangesAsync();
        HttpContext.RequestServices.GetService<SessionTracker>()?.Forget([id]);
        return NoContent();
    }

    /// <summary>Déconnexion : le jeton de cet appareil ne sert plus.</summary>
    [HttpPost("auth/logout")]
    public async Task<IActionResult> Logout([FromServices] TimeProvider clock)
    {
        if (HttpContext.Items[SessionTracker.ItemKey] is Guid id)
        {
            var session = await db.UserSessions.FirstOrDefaultAsync(s => s.Id == id);
            if (session is not null) { session.RevokedAt ??= clock.GetUtcNow(); await db.SaveChangesAsync(); }
            HttpContext.RequestServices.GetService<SessionTracker>()?.Forget([id]);
        }
        return NoContent();
    }

    /// <summary>Liaison du compte Riot à partir des informations lues via la LCU.</summary>
    [HttpPost("riot-accounts/link")]
    public async Task<RiotAccountDto> Link(LinkRiotRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Puuid) || string.IsNullOrWhiteSpace(req.GameName) || string.IsNullOrWhiteSpace(req.TagLine))
            throw new AppException("Informations Riot incomplètes.");
        var userId = User.UserId();
        var taken = await db.RiotAccounts.FirstOrDefaultAsync(r => r.Puuid == req.Puuid);
        if (taken is not null && taken.UserId != userId) throw new AppException("Ce compte Riot est déjà lié à un autre compte.", 409);

        var account = await db.RiotAccounts.FirstOrDefaultAsync(r => r.UserId == userId);
        if (account is null)
        {
            account = new RiotAccount { UserId = userId };
            db.RiotAccounts.Add(account);
        }
        account.Puuid = req.Puuid;
        account.GameName = req.GameName.Trim();
        account.TagLine = req.TagLine.Trim();
        account.RiotIdNormalized = Mapping.NormalizeRiotId(account.GameName, account.TagLine);
        account.Region = req.Region?.Trim() ?? "";
        if (req.ProfileIconId is > 0) account.ProfileIconId = req.ProfileIconId;
        account.LinkedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        return Mapping.ToDto(account);
    }

    [HttpGet("users/search")]
    public async Task<ActionResult<PlayerSearchResult>> Search([FromQuery] string riotId)
    {
        var parts = riotId.Split('#', 2);
        if (parts.Length != 2) throw new AppException("Format attendu : Pseudo#TAG.");
        var key = Mapping.NormalizeRiotId(parts[0], parts[1]);
        var account = await db.RiotAccounts.Include(r => r.User).FirstOrDefaultAsync(r => r.RiotIdNormalized == key);
        if (account is null) return NotFound(new { error = "Aucun joueur lié avec ce Riot ID." });
        return new PlayerSearchResult(account.UserId, account.User.DisplayName, account.RiotId, account.ProfileIconId);
    }

    /// <summary>Parmi ces PUUID (amis LoL lus via la LCU), lesquels ont un compte sur l'app.</summary>
    [HttpPost("users/lookup")]
    public async Task<List<RegisteredPlayer>> Lookup(LookupRequest req)
    {
        var puuids = (req.Puuids ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().Take(500).ToList();
        if (puuids.Count == 0) return [];
        var accounts = await db.RiotAccounts.Include(r => r.User).Where(r => puuids.Contains(r.Puuid)).ToListAsync();
        return accounts.Select(a => new RegisteredPlayer(a.Puuid, a.UserId, a.User.DisplayName, a.RiotId, a.ProfileIconId)).ToList();
    }

    /// <summary>Adversaires récents (pour l'écran « Nouveau défi »).</summary>
    [HttpGet("users/recent-opponents")]
    public async Task<List<PlayerSearchResult>> Recent()
    {
        var userId = User.UserId();
        var seriesIds = db.SeriesPlayers.Where(p => p.UserId == userId).Select(p => p.SeriesId);
        var opponents = await db.SeriesPlayers.Include(p => p.User).Include(p => p.RiotAccount).Include(p => p.Series)
            .Where(p => seriesIds.Contains(p.SeriesId) && p.UserId != userId)
            .OrderByDescending(p => p.Series.CreatedAt).Take(50).ToListAsync();
        return opponents.DistinctBy(p => p.UserId).Take(5)
            .Select(p => new PlayerSearchResult(p.UserId, p.User.DisplayName, p.RiotAccount.RiotId, p.RiotAccount.ProfileIconId)).ToList();
    }
}

[ApiController]
[Authorize]
[Route("api/v1/presets")]
public sealed class PresetsController(AppDbContext db) : ControllerBase
{
    public const int MaxPerUser = 12;

    [HttpGet]
    public async Task<PresetsResponse> List()
    {
        var userId = User.UserId();
        var mine = await db.UserPresets.Where(p => p.UserId == userId).OrderBy(p => p.CreatedAt).ToListAsync();
        return new PresetsResponse(BuiltInPresets.All.ToList(), mine.Select(ToDto).ToList());
    }

    [HttpPost]
    public async Task<PresetDto> Create(CreatePresetRequest req)
    {
        var userId = User.UserId();
        var name = req.Name?.Trim() ?? "";
        if (name.Length is < 1 or > 40) throw new AppException("Nom : entre 1 et 40 caractères.");
        try { req.Config.Validate(); } catch (DomainException e) { throw new AppException(e.Message); }
        if (await db.UserPresets.CountAsync(p => p.UserId == userId) >= MaxPerUser)
            throw new AppException($"Maximum {MaxPerUser} pré-configurations.");
        var preset = new UserPreset { UserId = userId, Name = name, Config = JsonSerializer.Serialize(req.Config, Mapping.Json) };
        db.UserPresets.Add(preset);
        await db.SaveChangesAsync();
        return ToDto(preset);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var preset = await db.UserPresets.FirstOrDefaultAsync(p => p.Id == id && p.UserId == User.UserId())
            ?? throw new AppException("Pré-configuration introuvable.", 404);
        db.UserPresets.Remove(preset);
        await db.SaveChangesAsync();
        return NoContent();
    }

    private static PresetDto ToDto(UserPreset p)
    {
        // Les anciennes configs contiennent encore bestOf : ignoré, le format se choisit au lancement.
        var config = JsonSerializer.Deserialize<PresetConfig>(p.Config, Mapping.Json)!;
        return new PresetDto(p.Id.ToString(), p.Name, Mapping.PresetLabel(config), config, false);
    }
}

[ApiController]
[Authorize]
[Route("api/v1/invitations")]
public sealed class InvitationsController(AppDbContext db, SeriesService seriesService, ISeriesNotifier notifier, TimeProvider clock) : ControllerBase
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    /// <summary>
    /// Invitations en attente me concernant. En 2v2, un défi reste listé tant que les trois invités n'ont pas
    /// tous accepté (y compris pour ceux qui ont déjà accepté), avec la réponse de chacun.
    /// </summary>
    [HttpGet]
    public async Task<List<InvitationDto>> List()
    {
        var userId = User.UserId();
        await ExpireAsync();
        var list = await Query().Where(i => (i.ToUserId == userId || i.FromUserId == userId)
                && (i.Status == InvitationStatus.PENDING || (i.GroupId != null && i.Status == InvitationStatus.ACCEPTED && i.SeriesId == null)))
            .OrderByDescending(i => i.CreatedAt).ToListAsync();
        var groups = await GroupsOf(list);
        // Le créateur d'un 2v2 voit une seule entrée par défi.
        return list.Where(i => i.GroupId is null || i.ToUserId == userId || groups[i.GroupId.Value].First().Id == i.Id)
            .Where(i => i.GroupId is null || groups[i.GroupId.Value].Any(m => m.Status == InvitationStatus.PENDING))
            .Select(i => ToDto(i, groups)).ToList();
    }

    [HttpPost]
    public async Task<InvitationDto> Create(CreateInvitationRequest req)
    {
        var userId = User.UserId();
        try { req.Config.Validate(); } catch (DomainException e) { throw new AppException(e.Message); }
        var me = await db.Users.Include(u => u.RiotAccount).FirstAsync(u => u.Id == userId);
        if (me.RiotAccount is null) throw new AppException("Lie d'abord ton compte Riot.");

        // Invités : en 2v2, trois joueurs sans équipe, les équipes sont tirées au sort au démarrage de la série.
        var guests = req.Config.TeamSize == 1
            ? [req.ToRiotId]
            : req.PlayerRiotIds ?? new[] { req.TeammateRiotId }.Concat(req.OpponentRiotIds ?? []).Where(id => id is not null).ToArray();
        if (guests.Length != 2 * req.Config.TeamSize - 1) throw new AppException("Choisis trois joueurs.");
        var seats = guests.Select((id, i) => (id, Slot.B, i)).ToList();

        var targets = new List<(RiotAccount Account, Slot Team, int Seat)>();
        foreach (var (riotId, team, seat) in seats)
        {
            var target = await FindAsync(riotId);
            if (target.UserId == userId) throw new AppException("Tu ne peux pas te défier toi-même.");
            if (targets.Any(t => t.Account.UserId == target.UserId)) throw new AppException($"{target.RiotId} est choisi deux fois.");
            targets.Add((target, team, seat));
        }

        var groupId = req.Config.TeamSize > 1 ? Guid.NewGuid() : (Guid?)null;
        var invitations = targets.Select(t => new Invitation
        {
            FromUserId = userId,
            ToUserId = t.Account.UserId,
            Config = JsonSerializer.Serialize(req.Config, Mapping.Json),
            GroupId = groupId,
            Team = t.Team,
            Seat = t.Seat,
            CreatedAt = clock.GetUtcNow(),
            ExpiresAt = clock.GetUtcNow() + Lifetime,
        }).ToList();
        db.Invitations.AddRange(invitations);
        await db.SaveChangesAsync();

        var saved = await Query().Where(i => invitations.Select(x => x.Id).Contains(i.Id)).ToListAsync();
        var groups = await GroupsOf(saved);
        foreach (var invitation in saved)
            await notifier.SendToUserAsync(invitation.ToUserId, "InvitationReceived", ToDto(invitation, groups));
        return ToDto(saved.First(i => i.Id == invitations[0].Id), groups);
    }

    [HttpPost("{id:guid}/accept")]
    public async Task<InvitationDto> Accept(Guid id)
    {
        var invitation = await Pending(id);
        var config = JsonSerializer.Deserialize<SeriesConfig>(invitation.Config, Mapping.Json)!;
        var members = invitation.GroupId is { } groupId
            ? await db.Invitations.Where(i => i.GroupId == groupId).ToListAsync()
            : [invitation];
        invitation.Status = InvitationStatus.ACCEPTED;

        // 2v2 : la série démarre quand les trois invités ont accepté, équipes tirées au sort à ce moment.
        if (members.All(m => m.Status == InvitationStatus.ACCEPTED))
        {
            var userIds = members.Select(m => m.ToUserId).Append(invitation.FromUserId).ToList();
            var users = await db.Users.Include(u => u.RiotAccount).Where(u => userIds.Contains(u.Id)).ToListAsync();
            if (users.Any(u => u.RiotAccount is null)) throw new AppException("Tous les joueurs doivent avoir lié leur compte Riot.");
            SeatedPlayer Seated(Guid uid, Slot slot, int seat) { var u = users.First(x => x.Id == uid); return new(u, u.RiotAccount!, slot, seat); }
            var ordered = members.OrderBy(m => m.Team).ThenBy(m => m.Seat).ToList();
            var seats = config.TeamSize == 1
                ? new[] { (Slot: Slot.B, Seat: 0) }
                : DrawService.DrawGuestSeats(config.TeamSize, DrawService.Rng(DrawService.NewSeed(), "teams"));
            var players = ordered.Select((m, i) => Seated(m.ToUserId, seats[i].Slot, seats[i].Seat)).Prepend(Seated(invitation.FromUserId, Slot.A, 0)).ToList();
            var series = seriesService.Create(config, players);
            foreach (var m in members) m.SeriesId = series.Id;
        }
        await db.SaveChangesAsync();
        await NotifyGroupAsync(invitation);
        return ToDto(await Query().FirstAsync(i => i.Id == id), await GroupsOf([invitation]));
    }

    [HttpPost("{id:guid}/decline")]
    public async Task<InvitationDto> Decline(Guid id)
    {
        var invitation = await Pending(id);
        invitation.Status = InvitationStatus.DECLINED;
        // 2v2 : un refus annule le défi pour tout le groupe.
        if (invitation.GroupId is { } groupId)
            foreach (var other in await db.Invitations.Where(i => i.GroupId == groupId && i.Id != id).ToListAsync())
                other.Status = InvitationStatus.DECLINED;
        await db.SaveChangesAsync();
        await NotifyGroupAsync(invitation);
        return ToDto(await Query().FirstAsync(i => i.Id == id), await GroupsOf([invitation]));
    }

    /// <summary>
    /// Prévient le créateur (et en 2v2 les autres invités) d'une réponse. L'invitation envoyée est celle
    /// qui vient de changer : son destinataire indique qui a répondu.
    /// </summary>
    private async Task NotifyGroupAsync(Invitation changed)
    {
        var dto = ToDto(await Query().FirstAsync(i => i.Id == changed.Id), await GroupsOf([changed]));
        var recipients = new HashSet<Guid> { changed.FromUserId };
        if (changed.GroupId is { } groupId)
            recipients.UnionWith(await db.Invitations.Where(i => i.GroupId == groupId && i.Id != changed.Id).Select(i => i.ToUserId).ToListAsync());
        foreach (var userId in recipients) await notifier.SendToUserAsync(userId, "InvitationUpdated", dto);
    }

    private async Task<RiotAccount> FindAsync(string? riotId)
    {
        var parts = (riotId ?? "").Split('#', 2);
        if (parts.Length != 2) throw new AppException("Format attendu : Pseudo#TAG.");
        var key = Mapping.NormalizeRiotId(parts[0], parts[1]);
        return await db.RiotAccounts.Include(r => r.User).FirstOrDefaultAsync(r => r.RiotIdNormalized == key)
            ?? throw new AppException($"Aucun joueur n'a lié le Riot ID {riotId}.", 404);
    }

    private async Task<Invitation> Pending(Guid id)
    {
        await ExpireAsync();
        var invitation = await db.Invitations.FirstOrDefaultAsync(i => i.Id == id) ?? throw new AppException("Invitation introuvable.", 404);
        if (invitation.ToUserId != User.UserId()) throw new AppException("Cette invitation ne t'est pas destinée.", 403);
        if (invitation.Status != InvitationStatus.PENDING) throw new AppException($"Invitation déjà traitée ({invitation.Status}).", 409);
        return invitation;
    }

    private async Task ExpireAsync()
    {
        var now = clock.GetUtcNow();
        var expired = await db.Invitations.Where(i => (i.Status == InvitationStatus.PENDING || (i.GroupId != null && i.Status == InvitationStatus.ACCEPTED && i.SeriesId == null))
            && i.ExpiresAt < now).ToListAsync();
        foreach (var i in expired) i.Status = InvitationStatus.EXPIRED;
        if (expired.Count > 0) await db.SaveChangesAsync();
    }

    private IQueryable<Invitation> Query() => db.Invitations
        .Include(i => i.FromUser).ThenInclude(u => u.RiotAccount)
        .Include(i => i.ToUser).ThenInclude(u => u.RiotAccount);

    /// <summary>Membres de chaque groupe 2v2 présent dans la liste, triés par équipe puis place.</summary>
    private async Task<Dictionary<Guid, List<Invitation>>> GroupsOf(IEnumerable<Invitation> invitations)
    {
        var ids = invitations.Where(i => i.GroupId is not null).Select(i => i.GroupId!.Value).Distinct().ToList();
        if (ids.Count == 0) return [];
        var members = await Query().Where(i => i.GroupId != null && ids.Contains(i.GroupId.Value)).ToListAsync();
        return members.GroupBy(i => i.GroupId!.Value).ToDictionary(g => g.Key, g => g.OrderBy(i => i.Team).ThenBy(i => i.Seat).ToList());
    }

    private static PlayerSearchResult Ref(User u) => new(u.Id, u.DisplayName, u.RiotAccount?.RiotId ?? "", u.RiotAccount?.ProfileIconId);

    private static InvitationDto ToDto(Invitation i, IReadOnlyDictionary<Guid, List<Invitation>> groups)
    {
        var config = JsonSerializer.Deserialize<SeriesConfig>(i.Config, Mapping.Json)!;
        var group = i.GroupId is { } g && groups.TryGetValue(g, out var members)
            ? members.Select(m => new InvitationMemberDto(Ref(m.ToUser), m.Team.ToString(), m.Status.ToString())).ToList()
            : null;
        return new InvitationDto(i.Id, i.Status.ToString(), config, Mapping.ConfigLabel(config), Ref(i.FromUser), Ref(i.ToUser),
            i.CreatedAt, i.ExpiresAt, i.SeriesId, group);
    }
}

[ApiController]
[Authorize]
[Route("api/v1/series")]
public sealed class SeriesController(SeriesService series) : ControllerBase
{
    [HttpGet]
    public Task<List<SeriesSummaryDto>> List([FromQuery] SeriesStatus? status) => series.ListAsync(User.UserId(), status);

    [HttpGet("history")]
    public Task<List<HistoryEntryDto>> History() => series.HistoryAsync(User.UserId(), finishedOnly: true, take: 50);

    /// <summary>Données brutes des statistiques : toutes les séries du joueur, agrégées côté client.</summary>
    [HttpGet("stats")]
    public Task<List<HistoryEntryDto>> Stats() => series.HistoryAsync(User.UserId(), finishedOnly: false, take: 500);

    /// <summary>Récapitulatif détaillé d'une série (même forme qu'une entrée d'historique).</summary>
    [HttpGet("{id:guid}/recap")]
    public async Task<HistoryEntryDto> Recap(Guid id) =>
        (await series.HistoryAsync(User.UserId(), finishedOnly: false, take: 1, seriesId: id)).FirstOrDefault()
        ?? throw new AppException("Série introuvable.", 404);

    [HttpGet("{id:guid}")]
    public Task<SeriesStateDto> Get(Guid id) => series.GetStateAsync(id, User.UserId());

    [HttpPut("{id:guid}/pool")]
    public async Task<SeriesStateDto> Pool(Guid id, PoolRequest req)
    {
        await series.UpdatePoolAsync(id, User.UserId(), req.ChampionIds ?? [], req.FreeChampionIds);
        return await series.GetStateAsync(id, User.UserId());
    }

    [HttpPut("{id:guid}/deck")]
    public async Task<SeriesStateDto> Deck(Guid id, DeckRequest req)
    {
        await series.SetDeckAsync(id, User.UserId(), req.ChampionIds ?? []);
        return await series.GetStateAsync(id, User.UserId());
    }

    [HttpPut("{id:guid}/spell-budget")]
    public async Task<SeriesStateDto> SpellBudget(Guid id, SpellBudgetRequest req)
    {
        await series.SetSpellBudgetAsync(id, User.UserId(), req.Tokens ?? []);
        return await series.GetStateAsync(id, User.UserId());
    }
}

[ApiController]
[Route("api/v1/reference")]
public sealed class ReferenceController(ReferenceDataService reference) : ControllerBase
{
    /// <summary>Champions et sorts (Data Dragon) ; sorts filtrés sur l'Abîme hurlant.</summary>
    [HttpGet]
    public object Get() => new
    {
        reference.Current.Version,
        reference.Current.Champions,
        Spells = reference.Current.Spells.Where(s => reference.AllowedSpellIds.Contains(s.Id)).ToList(),
    };
}

public static class Mapping
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public static string NormalizeRiotId(string gameName, string tagLine) => $"{gameName.Trim()}#{tagLine.Trim()}".ToLowerInvariant();

    public static UserDto ToDto(User u) => new(u.Id, u.Email, u.DisplayName, u.RiotAccount is null ? null : ToDto(u.RiotAccount), u.AvatarChampionId);

    public static RiotAccountDto ToDto(RiotAccount r) => new(r.Puuid, r.GameName, r.TagLine, r.Region, r.RiotId, r.ProfileIconId);

    public static string ConfigLabel(SeriesConfig c) =>
        $"{(c.TeamSize > 1 ? $"{c.TeamSize}v{c.TeamSize} · " : "")}BO{c.BestOf} · {Label(c.ChampionMode, c.SpellMode, c.Lab is { } lab ? lab.Label : WinExpression.Describe(c.WinExpression!))}";

    public static string PresetLabel(PresetConfig c) => Label(c.ChampionMode, c.SpellMode, WinExpression.Describe(c.WinExpression));

    private static string Label(ChampionMode championMode, SpellMode spellMode, string winLabel)
    {
        var mode = championMode switch { ChampionMode.MIRROR => "Miroir", ChampionMode.RANDOM => "Aléatoire", ChampionMode.MIRROR_DECK => "Deck miroir", _ => "Deck" };
        var spells = spellMode switch { SpellMode.FREE => "Sorts libres", SpellMode.DECK_COMPOSED => "Deck de sorts composé", _ => "Deck de sorts aléatoire" };
        return $"{mode} · {spells} · {winLabel}";
    }
}
