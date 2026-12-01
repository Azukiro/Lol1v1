using Api.Domain;

namespace Api.Data;

public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>Champion choisi comme icône de profil (CommunityDragon champion-icons/{id}.png).</summary>
    public int? AvatarChampionId { get; set; }
    /// <summary>SHA-256 du jeton « mot de passe oublié » en cours (le jeton lui-même n'est que dans l'email).</summary>
    public string? PasswordResetHash { get; set; }
    public DateTimeOffset? PasswordResetExpiresAt { get; set; }
    /// <summary>Jetons émis avant cette date refusés (posée au changement de mot de passe : déconnecte tout).</summary>
    public DateTimeOffset? TokensValidAfter { get; set; }
    public RiotAccount? RiotAccount { get; set; }
}

/// <summary>
/// Appareil connecté : une ligne par jeton de connexion, créée à sa première requête (les jetons émis avant
/// le suivi apparaissent donc aussi). Révoquer la ligne déconnecte l'appareil.
/// </summary>
public class UserSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    /// <summary>SHA-256 du jeton (le jeton lui-même n'est jamais stocké).</summary>
    public string TokenHash { get; set; } = "";
    /// <summary>Résumé lisible : « Chrome · Windows », « App Duelyst · Windows », « Safari · iPhone ».</summary>
    public string Label { get; set; } = "";
    public string UserAgent { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public class RiotAccount
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public string Puuid { get; set; } = "";
    public string GameName { get; set; } = "";
    public string TagLine { get; set; } = "";
    /// <summary>Riot ID normalisé en minuscules ("pseudo#euw") pour la recherche.</summary>
    public string RiotIdNormalized { get; set; } = "";
    public string Region { get; set; } = "";
    /// <summary>Icône d'invocateur (Data Dragon img/profileicon/{id}.png), rafraîchie à chaque liaison.</summary>
    public int? ProfileIconId { get; set; }
    public DateTimeOffset LinkedAt { get; set; } = DateTimeOffset.UtcNow;

    public string RiotId => $"{GameName}#{TagLine}";
}

/// <summary>Configuration de série enregistrée par un joueur pour la réutiliser.</summary>
public class UserPreset
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Configuration de série (jsonb).</summary>
    public string Config { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class Invitation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FromUserId { get; set; }
    public User FromUser { get; set; } = null!;
    public Guid ToUserId { get; set; }
    public User ToUser { get; set; } = null!;
    /// <summary>Configuration de série (jsonb).</summary>
    public string Config { get; set; } = "{}";
    public InvitationStatus Status { get; set; } = InvitationStatus.PENDING;
    /// <summary>2v2 : invitations d'un même défi (coéquipier + 2 adversaires), null en 1v1.</summary>
    public Guid? GroupId { get; set; }
    /// <summary>
    /// 2v2 : ordre de l'invité (Team B, Seat 0..2). Les équipes de la série sont tirées au sort quand tous ont
    /// accepté (anciennes invitations : coéquipier choisi en A, ignoré au tirage).
    /// </summary>
    public Slot Team { get; set; } = Slot.B;
    public int Seat { get; set; }
    public Guid? SeriesId { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class Series
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int BestOf { get; set; }
    /// <summary>Joueurs par équipe : 1 (1v1) ou 2 (2v2).</summary>
    public int TeamSize { get; set; } = 1;
    public ChampionMode ChampionMode { get; set; }
    public SpellMode SpellMode { get; set; }
    /// <summary>Arbre ET/OU (jsonb).</summary>
    public string WinExpression { get; set; } = "{}";
    /// <summary>Mode expérimental du labo (jsonb), null pour une série standard.</summary>
    public string? LabConfig { get; set; }
    public SeriesStatus Status { get; set; } = SeriesStatus.SETUP;
    public Guid? WinnerPlayerId { get; set; }
    public string DrawSeed { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? FinishedAt { get; set; }

    public List<SeriesPlayer> Players { get; set; } = [];
    public List<Round> Rounds { get; set; } = [];
    public List<Ban> Bans { get; set; } = [];
}

public class SeriesPlayer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SeriesId { get; set; }
    public Series Series { get; set; } = null!;
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public Guid RiotAccountId { get; set; }
    public RiotAccount RiotAccount { get; set; } = null!;
    /// <summary>Équipe du joueur (A = celle du créateur).</summary>
    public Slot Slot { get; set; }
    /// <summary>Place dans l'équipe (0 = capitaine) : en miroir 2v2, les joueurs de même place jouent le même champion.</summary>
    public int Seat { get; set; }
    /// <summary>Manches gagnées par son équipe.</summary>
    public int RoundsWon { get; set; }
    /// <summary>{ "owned": [ids], "free": [ids] } (jsonb).</summary>
    public string? PoolSnapshot { get; set; }
    public DateTimeOffset? PoolUpdatedAt { get; set; }
    public DateTimeOffset? DeckLockedAt { get; set; }
    public DateTimeOffset? SpellBudgetLockedAt { get; set; }

    public List<DeckChampion> Deck { get; set; } = [];
    public List<SpellToken> SpellTokens { get; set; } = [];
}

public class DeckChampion
{
    public Guid SeriesPlayerId { get; set; }
    public int ChampionId { get; set; }
    public bool Banned { get; set; }
    public Guid? ConsumedInRoundId { get; set; }
}

public class Ban
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SeriesId { get; set; }
    public Guid ByPlayerId { get; set; }
    public Guid TargetPlayerId { get; set; }
    public int ChampionId { get; set; }
    public DateTimeOffset SubmittedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class SpellToken
{
    public Guid SeriesPlayerId { get; set; }
    public int SpellId { get; set; }
    public int QuantityInitial { get; set; }
    public int QuantityLeft { get; set; }
}

public class Round
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SeriesId { get; set; }
    public Series Series { get; set; } = null!;
    public int Number { get; set; }
    public int Attempt { get; set; } = 1;
    public RoundStatus Status { get; set; } = RoundStatus.ASSIGNMENT;
    public string? VoidReason { get; set; }
    public long? LolGameId { get; set; }
    public Guid? WinnerPlayerId { get; set; }
    /// <summary>{ condition, threshold, eventTime, singleSource, label } (jsonb).</summary>
    public string? WinningCondition { get; set; }
    /// <summary>Labo : objectifs secrets tirés pour la manche (jsonb).</summary>
    public string? LabState { get; set; }
    /// <summary>Joueur ayant demandé l'annulation, en attente de l'accord de l'équipe adverse.</summary>
    public Guid? VoidRequestedBy { get; set; }
    /// <summary>Votes de résolution de litige par équipe : slot du vainqueur désigné, ou "VOID".</summary>
    public string? DisputeVoteA { get; set; }
    public string? DisputeVoteB { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }

    public List<RoundAssignment> Assignments { get; set; } = [];
    public List<Observation> Observations { get; set; } = [];
}

public class RoundAssignment
{
    public Guid RoundId { get; set; }
    public Guid PlayerId { get; set; }
    /// <summary>Null tant que le joueur n'a pas choisi (mode deck).</summary>
    public int? ChampionId { get; set; }
    public int? Spell1Id { get; set; }
    public int? Spell2Id { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public DateTimeOffset? RevealedAt { get; set; }
    /// <summary>Dernier état de sélection remonté par le client (contrôle du pick).</summary>
    public int? ReportedChampionId { get; set; }
    public int? ReportedSpell1Id { get; set; }
    public int? ReportedSpell2Id { get; set; }
    public bool ReportedLocked { get; set; }
    public bool GameStartedReported { get; set; }
}

public class Observation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RoundId { get; set; }
    public Guid ReportedByPlayerId { get; set; }
    public ObservationType Type { get; set; }
    public string EventId { get; set; } = "";
    public double EventTime { get; set; }
    /// <summary>{ subject: "SELF"|"OPPONENT", value?: n, ... } (jsonb).</summary>
    public string Payload { get; set; } = "{}";
    /// <summary>Bénéficiaire résolu en joueur absolu.</summary>
    public Guid? SubjectPlayerId { get; set; }
    public int? Value { get; set; }
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Stock de capsules d'un joueur : une capsule gagnée par heure jusqu'au plafond, essence des doublons.</summary>
public class CapsuleWallet
{
    public Guid UserId { get; set; }
    /// <summary>Capsules en stock à <see cref="AccrualAnchor"/>.</summary>
    public int Stored { get; set; }
    /// <summary>Capsules prestige en stock (forgées uniquement, pas d'accumulation).</summary>
    public int PremiumStored { get; set; }
    /// <summary>Point de départ de l'heure en cours.</summary>
    public DateTimeOffset AccrualAnchor { get; set; }
    public int Essence { get; set; }
    public int TotalOpened { get; set; }
    /// <summary>Tirages consécutifs sans Épique ou mieux (garantie).</summary>
    public int SinceEpic { get; set; }
    /// <summary>Notification « stock plein » déjà envoyée (remise à zéro à l'ouverture).</summary>
    public bool FullNotified { get; set; }
    /// <summary>Roster mis en avant : 5 objets possédés, un par poste (jsonb, [{kind,itemId}|null] × 5).</summary>
    public string? Roster { get; set; }
    /// <summary>Équipes enregistrées (jsonb, [{name,slots}]) ; celle d'indice <see cref="ActiveTeam"/> est recopiée dans <see cref="Roster"/>.</summary>
    public string? Teams { get; set; }
    public int ActiveTeam { get; set; }
    /// <summary>Geste d'excuse (panne de novembre 2026) : un champion Exalté à choisir parmi 5, pas encore réclamé.</summary>
    public bool ApologyPending { get; set; }
    /// <summary>Les 5 champions proposés pour le geste d'excuse (jsonb, [id] × 5), tirés une fois pour ne pas relancer en rechargeant.</summary>
    public string? ApologyOffer { get; set; }
    /// <summary>Jeton de concurrence, incrémenté à chaque écriture (AppDbContext) : deux requêtes simultanées ne dépensent pas le même stock.</summary>
    public int Version { get; set; }
}

/// <summary>Objet possédé (champion ou skin) et nombre d'exemplaires obtenus.</summary>
public class CollectionItem
{
    public Guid UserId { get; set; }
    public Api.Domain.Capsules.CapsuleItemKind Kind { get; set; }
    public int ItemId { get; set; }
    public int Count { get; set; }
    public DateTimeOffset FirstObtainedAt { get; set; }
}

/// <summary>Historique des ouvertures.</summary>
public class CapsuleDrop
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Api.Domain.Capsules.CapsuleItemKind Kind { get; set; }
    public int ItemId { get; set; }
    public Api.Domain.Capsules.Rarity Rarity { get; set; }
    public bool IsNew { get; set; }
    public DateTimeOffset OpenedAt { get; set; }
}

/// <summary>Abonnement Web Push d'un navigateur (PWA des capsules).</summary>
public class PushSubscriptionEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Endpoint { get; set; } = "";
    public string P256dh { get; set; } = "";
    public string Auth { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Lien d'amitié des reliques, une ligne par sens : ajouter un ami crée aussi le lien inverse.</summary>
public class RelicFriend
{
    public Guid UserId { get; set; }
    public Guid FriendId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Cote de combat d'un joueur (ladder global des reliques).</summary>
public class BattleProfile
{
    public Guid UserId { get; set; }
    public int Rating { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    /// <summary>Saison de la cote ("2026-10", puis "2026-11-16") ; une saison passée est archivée puis remise à niveau.</summary>
    public string SeasonId { get; set; } = "";
    /// <summary>Meilleure cote de la saison.</summary>
    public int PeakRating { get; set; }
    /// <summary>Palier final de la saison précédente (cadre de l'icône), relevé à la bascule de saison ; null = pas classé.</summary>
    public Api.Domain.Battle.Tier? SeasonTier { get; set; }
    /// <summary>XP du pass de la saison en cours.</summary>
    public int PassXp { get; set; }
    /// <summary>Dernier niveau du pass dont la récompense a été versée.</summary>
    public int PassLevel { get; set; }
    /// <summary>Pass terminé : cadre animé « Légende », de la fin du pass jusqu'à la fin de la saison suivante.</summary>
    public bool Legend { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Bilan d'un joueur en fin de saison, avec les reliques versées.</summary>
public class SeasonResult
{
    public Guid UserId { get; set; }
    public string SeasonId { get; set; } = "";
    public int Rating { get; set; }
    public int PeakRating { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    public int Rank { get; set; }
    public Api.Domain.Battle.Tier Tier { get; set; }
    public int RewardStandard { get; set; }
    public int RewardPremium { get; set; }
    /// <summary>Niveau du pass atteint pendant la saison.</summary>
    public int PassLevel { get; set; }
    /// <summary>Bilan déjà montré au joueur.</summary>
    public bool Seen { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Meilleur score d'un joueur contre le boss d'une semaine, puis récompense versée à la fin de la semaine.</summary>
public class BossScore
{
    /// <summary>Semaine ISO du boss, « 2026-W47 ».</summary>
    public string WeekId { get; set; } = "";
    public Guid UserId { get; set; }
    public int Best { get; set; }
    public int Attempts { get; set; }
    /// <summary>Jour local (« 2026-11-16 ») des tentatives comptées dans <see cref="DayAttempts"/>.</summary>
    public string Day { get; set; } = "";
    public int DayAttempts { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public bool Paid { get; set; }
    public int Rank { get; set; }
    public int RewardStandard { get; set; }
    public int RewardPremium { get; set; }
    /// <summary>Résultat de fin de semaine déjà montré au joueur.</summary>
    public bool Seen { get; set; }
}

/// <summary>
/// Partie en cours contre le boss : graine et équipes figées au lancement (la tentative est déjà comptée), choix du joueur
/// à chaque décision. Rejouée depuis le début à chaque choix ; Done = terminée et scorée.
/// </summary>
public class BossRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string WeekId { get; set; } = "";
    public int Seed { get; set; }
    /// <summary>Équipes figées (jsonb, listes de <see cref="Api.Domain.Battle.BattleUnit"/>) : A = joueur, B = boss.</summary>
    public string TeamA { get; set; } = "[]";
    public string TeamB { get; set; } = "[]";
    /// <summary>Choix déjà faits, dans l'ordre des décisions (« 0,2,1 »).</summary>
    public string Choices { get; set; } = "";
    public bool Done { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Notification déjà envoyée (clé unique : « event:2026-W47 », « revenge:{id} »…), pour ne l'envoyer qu'une fois.</summary>
public class PushLog
{
    public string Key { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Patch de méta d'une semaine (buffs et nerfs), figé à sa création.</summary>
public class MetaPatch
{
    /// <summary>Semaine ISO, « 2026-W44 ».</summary>
    public string Id { get; set; } = "";
    public int Number { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    /// <summary>Changements (jsonb, liste de <see cref="Api.Domain.Battle.MetaChange"/>).</summary>
    public string Changes { get; set; } = "[]";
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Combat asynchrone : roster de l'attaquant contre le roster du défenseur, figé au moment de l'attaque.</summary>
public class RelicBattle
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AttackerId { get; set; }
    public Guid DefenderId { get; set; }
    public int Seed { get; set; }
    public bool AttackerWon { get; set; }
    public int AttackerRatingBefore { get; set; }
    public int AttackerRatingAfter { get; set; }
    public int DefenderRatingBefore { get; set; }
    public int DefenderRatingAfter { get; set; }
    /// <summary>Essence gagnée par l'attaquant (0 hors victoire ou au-delà du plafond quotidien).</summary>
    public int Essence { get; set; }
    /// <summary>Code du lien public de rejeu (créé au premier partage).</summary>
    public string? ShareCode { get; set; }
    /// <summary>Déroulé et bilans (jsonb, <see cref="Api.Domain.Battle.BattleOutcome"/>).</summary>
    public string Result { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
}
