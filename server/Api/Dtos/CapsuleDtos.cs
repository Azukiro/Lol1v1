using Api.Domain.Capsules;

namespace Api.Dtos;

public sealed record CapsuleStateDto(
    int Available, int MaxStock, int NotifyAt, DateTimeOffset? NextAt, int IntervalSeconds,
    int Essence, int EssencePerCapsule, int PityIn, int TotalOpened, DateTimeOffset ServerTime,
    int PremiumAvailable, int EssencePerPremium, bool Debug = false, bool ApologyPending = false);

public sealed record CapsuleDropDto(CapsuleItemKind Kind, int ItemId, Rarity Rarity, bool IsNew, int Count, int Essence, bool Guaranteed);

public sealed record OpenCapsulesRequest(int Count, CapsuleType Type = CapsuleType.STANDARD);
public sealed record BuyCapsuleRequest(CapsuleType Type = CapsuleType.STANDARD);
public sealed record OpenCapsulesResponse(List<CapsuleDropDto> Drops, CapsuleStateDto State);

/// <summary>Geste d'excuse : les 5 champions Exaltés proposés, un seul à garder.</summary>
public sealed record ApologyOfferDto(List<int> ChampionIds);
public sealed record ClaimApologyRequest(int ChampionId);

public sealed record OwnedItemDto(CapsuleItemKind Kind, int ItemId, int Count, DateTimeOffset FirstObtainedAt);
public sealed record CapsuleHistoryDto(CapsuleItemKind Kind, int ItemId, Rarity Rarity, bool IsNew, DateTimeOffset OpenedAt);
public sealed record CollectionResponse(
    List<OwnedItemDto> Items, List<CapsuleHistoryDto> Recent, List<RosterSlotDto?> Roster, List<TeamDto>? Teams = null, int ActiveTeam = 0,
    RotationDto? Rotation = null);

/// <summary>Équipe enregistrée : l'équipe active est le roster qui attaque et défend.</summary>
public sealed record TeamDto(string Name, List<RosterSlotDto?> Slots);
public sealed record TeamsDto(List<TeamDto> Teams, int Active, List<RosterSlotDto?> Roster);
public sealed record RenameTeamRequest(string Name);

/// <summary>Objet placé à un poste du roster (TOP, JUNGLE, MID, BOT, SUPPORT dans cet ordre).</summary>
/// <summary>Loan = champion prêté par la rotation de la semaine (Kind CHAMPION, ItemId = champion), non possédé, rareté COMMON.</summary>
public sealed record RosterSlotDto(CapsuleItemKind Kind, int ItemId, bool Loan = false);

/// <summary>Rotation de la semaine : champions jouables par tous sans les posséder, jusqu'à EndsAt.</summary>
public sealed record RotationDto(string WeekId, DateTimeOffset EndsAt, List<int> ChampionIds, Rarity Rarity);
public sealed record RosterRequest(List<RosterSlotDto?> Slots);
public sealed record PlayerCardDto(
    Guid UserId, string DisplayName, string? RiotId, int? ProfileIconId, int Owned, int TotalOpened, List<RosterSlotDto?> Roster, bool Added, int? AvatarChampionId = null,
    Api.Domain.Battle.Tier? Frame = null, bool Legend = false);
public sealed record PlayerCollectionDto(PlayerCardDto Player, List<OwnedItemDto> Items);
/// <summary>Riot ID / pseudo saisi, ou identifiant d'un joueur déjà affiché (suggestion).</summary>
public sealed record AddFriendRequest(string? Query, Guid? UserId = null);
public sealed record AvatarRequest(int ChampionId);

public sealed record CatalogChampionDto(int Id, string Name, string Alias, string[] Roles, Api.Domain.Battle.Talent Talent, Api.Domain.Battle.ChampionProfile? Profile);
public sealed record CatalogSkinDto(int Id, int ChampionId, int Num, string Name, Rarity Rarity, int[] Lines, bool Legacy, string? Load);
public sealed record CatalogLineDto(int Id, string Name);
public sealed record RarityOddsDto(Rarity Rarity, double Percent, int DuplicateEssence);
/// <summary>Taux d'un type de capsule et son prix en essence.</summary>
public sealed record CapsuleOddsDto(CapsuleType Type, int EssenceCost, List<RarityOddsDto> Rates);
public sealed record CapsuleCatalogDto(
    List<CatalogChampionDto> Champions, List<CatalogSkinDto> Skins, List<CatalogLineDto> Lines, List<CapsuleOddsDto> Odds, int PityThreshold,
    QueenPackDto? Queen = null);

/// <summary>
/// Relique de la Reine : que des objets d'Ahri (ses skins, et Ahri elle-même au palier Exalté), aux taux de la relique standard
/// renormalisés sur les raretés où elle a quelque chose. Payée en essence et ouverte aussitôt.
/// </summary>
public sealed record QueenPackDto(int ChampionId, int EssenceCost, int Items, List<RarityOddsDto> Rates);

/// <summary>Apology : remet le geste d'excuse en attente (nouveau tirage de 5 champions).</summary>
public sealed record DebugGrantRequest(int Count, int Essence = 0, int Premium = 0, bool Apology = false);

public sealed record PushKeyDto(string? PublicKey);
public sealed record PushSubscribeRequest(string Endpoint, string P256dh, string Auth);
public sealed record PushUnsubscribeRequest(string Endpoint);

/// <summary>
/// Fil du Club : gros tirages des amis (Épique ou mieux, nouveaux) et combats entre amis ou contre soi.
/// Kind = DROP (Player, ItemKind, ItemId, Rarity) ou BATTLE (Attacker, Defender, AttackerWon, BattleId).
/// </summary>
public sealed record FeedItemDto(
    string Kind, DateTimeOffset At, PlayerCardDto? Player = null, CapsuleItemKind? ItemKind = null, int? ItemId = null, Rarity? Rarity = null,
    PlayerCardDto? Attacker = null, PlayerCardDto? Defender = null, bool? AttackerWon = null, Guid? BattleId = null);
