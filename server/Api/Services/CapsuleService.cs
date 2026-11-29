using System.Collections.Concurrent;
using Api.Data;
using Api.Domain.Capsules;
using Api.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

public sealed class CapsuleOptions
{
    public int IntervalMinutes { get; set; } = 60;
    public int MaxStock { get; set; } = 10;
    /// <summary>Stock à partir duquel une notification push est envoyée.</summary>
    public int NotifyAt { get; set; } = 10;
    /// <summary>Capsules offertes à la première visite.</summary>
    public int WelcomeCapsules { get; set; } = 3;
    public int EssencePerCapsule { get; set; } = 150;
    public int EssencePerPremium { get; set; } = 600;
    /// <summary>Prix de la Relique de la Reine (que des objets d'Ahri), payée en essence et ouverte aussitôt.</summary>
    public int EssencePerQueen { get; set; } = 1500;
    public int MaxOpenAtOnce { get; set; } = 10;
    /// <summary>Équipe de départ offerte à la création du portefeuille (un skin COMMON par poste).</summary>
    public bool StarterTeam { get; set; } = true;

    public TimeSpan Interval => TimeSpan.FromMinutes(IntervalMinutes);
}

/// <summary>Verrou par joueur : deux ouvertures simultanées ne dépensent pas la même capsule. Une seule instance d'API en V1.</summary>
public sealed class CapsuleLocks
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _locks = new();

    public async Task<IDisposable> AcquireAsync(Guid userId)
    {
        var sem = _locks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
        await sem.WaitAsync();
        return new Releaser(sem);
    }

    private sealed class Releaser(SemaphoreSlim sem) : IDisposable
    {
        public void Dispose() => sem.Release();
    }
}

public sealed class CapsuleService(
    AppDbContext db, CapsuleCatalogService catalogs, CapsuleLocks locks, TimeProvider clock,
    Microsoft.Extensions.Options.IOptions<CapsuleOptions> options, RotationService rotation)
{
    private readonly CapsuleOptions _o = options.Value;

    public async Task<CapsuleStateDto> GetStateAsync(Guid userId)
    {
        var wallet = await GetOrCreateWalletAsync(userId);
        Normalize(wallet);
        await db.SaveChangesAsync();
        return ToDto(wallet);
    }

    public async Task<OpenCapsulesResponse> OpenAsync(Guid userId, int count, CapsuleType type = CapsuleType.STANDARD)
    {
        if (count < 1 || count > _o.MaxOpenAtOnce) throw new AppException($"Entre 1 et {_o.MaxOpenAtOnce} reliques à la fois.");
        var catalog = await catalogs.GetAsync();
        using var _ = await locks.AcquireAsync(userId);

        var wallet = await GetOrCreateWalletAsync(userId);
        Normalize(wallet);
        var premium = type == CapsuleType.PREMIUM;
        var stock = premium ? wallet.PremiumStored : wallet.Stored;
        if (stock < count) throw new AppException(stock == 0 ? $"Aucune relique{(premium ? " prestige" : "")} disponible." : $"Seulement {stock} relique(s) disponible(s).", 409);

        var owned = await db.CollectionItems.Where(c => c.UserId == userId).ToDictionaryAsync(c => (c.Kind, c.ItemId));
        var available = Enum.GetValues<Rarity>().Where(r => r == CapsuleRules.ChampionRarity ? catalog.Champions.Count > 0 : catalog.SkinsByRarity[r].Any()).ToHashSet();
        var drops = new List<CapsuleDropDto>();

        for (var i = 0; i < count; i++)
        {
            var guaranteed = wallet.SinceEpic >= CapsuleRules.PityThreshold - 1;
            var rarity = CapsuleRules.RollRarity(CryptoRandom.Instance, type, guaranteed, available);
            var (kind, itemId) = Pick(catalog, rarity, owned);
            if (premium) wallet.PremiumStored--; else wallet.Stored--;
            drops.Add(Grant(wallet, owned, userId, kind, itemId, rarity, guaranteed && !premium));
        }
        if (wallet.Stored < _o.NotifyAt) wallet.FullNotified = false;
        await db.SaveChangesAsync();
        return new OpenCapsulesResponse(drops, ToDto(wallet));
    }

    /// <summary>
    /// Objets de la Relique de la Reine, par rareté : les skins d'Ahri à leur rareté, Ahri elle-même au palier Exalté.
    /// Vide si le catalogue n'a pas Ahri.
    /// </summary>
    public static Dictionary<Rarity, List<(CapsuleItemKind Kind, int Id)>> QueenPool(CapsuleCatalog catalog)
    {
        var ahri = catalog.Champions.FirstOrDefault(c => c.Alias == CapsuleRules.QueenAlias);
        if (ahri is null) return [];
        var pool = catalog.Skins.Where(sk => sk.ChampionId == ahri.Id)
            .GroupBy(sk => sk.Rarity).ToDictionary(g => g.Key, g => g.Select(sk => (CapsuleItemKind.SKIN, sk.Id)).ToList());
        pool[CapsuleRules.ChampionRarity] = [(CapsuleItemKind.CHAMPION, ahri.Id)];
        return pool;
    }

    /// <summary>
    /// Relique de la Reine : débite l'essence et ouvre aussitôt une relique limitée aux objets d'Ahri, aux taux de la relique standard
    /// (raretés sans objet d'Ahri retirées). La garantie Épique s'applique ; un doublon rapporte l'essence habituelle de sa rareté.
    /// </summary>
    public async Task<OpenCapsulesResponse> OpenQueenAsync(Guid userId)
    {
        var catalog = await catalogs.GetAsync();
        var pool = QueenPool(catalog);
        if (pool.Count == 0) throw new AppException("La Relique de la Reine n'est pas disponible pour le moment.", 503);
        using var _ = await locks.AcquireAsync(userId);
        var wallet = await GetOrCreateWalletAsync(userId);
        Normalize(wallet);
        if (wallet.Essence < _o.EssencePerQueen) throw new AppException($"Il faut {_o.EssencePerQueen} essences pour la Relique de la Reine.", 409);
        wallet.Essence -= _o.EssencePerQueen;

        var owned = await db.CollectionItems.Where(c => c.UserId == userId).ToDictionaryAsync(c => (c.Kind, c.ItemId));
        var guaranteed = wallet.SinceEpic >= CapsuleRules.PityThreshold - 1;
        var rarity = CapsuleRules.RollRarity(CryptoRandom.Instance, CapsuleType.STANDARD, guaranteed, pool.Keys.ToHashSet());
        var items = pool[rarity];
        // Comme les autres reliques : un doublon est retiré une fois pour favoriser les nouveautés.
        var pick = items[CryptoRandom.Instance.Next(items.Count)];
        if (owned.ContainsKey(pick)) pick = items[CryptoRandom.Instance.Next(items.Count)];
        var drop = Grant(wallet, owned, userId, pick.Kind, pick.Id, rarity, guaranteed);
        await db.SaveChangesAsync();
        return new OpenCapsulesResponse([drop], ToDto(wallet));
    }

    public const int ApologyChoices = 5;

    /// <summary>
    /// Geste d'excuse : 5 champions tirés au hasard (une seule fois, enregistrés), en priorité parmi ceux que le joueur n'a pas.
    /// </summary>
    public async Task<ApologyOfferDto> GetApologyOfferAsync(Guid userId)
    {
        var catalog = await catalogs.GetAsync();
        using var _ = await locks.AcquireAsync(userId);
        var wallet = await GetOrCreateWalletAsync(userId);
        if (!wallet.ApologyPending) throw new AppException("Ce cadeau a déjà été récupéré.", 409);
        var offer = ParseOffer(wallet.ApologyOffer);
        if (offer.Count == 0 || offer.Any(id => !catalog.ChampionById.ContainsKey(id)))
        {
            if (catalog.Champions.Count == 0) throw new AppException("Le catalogue n'est pas encore chargé, réessaie dans un instant.", 503);
            var owned = (await db.CollectionItems.Where(c => c.UserId == userId && c.Kind == CapsuleItemKind.CHAMPION)
                .Select(c => c.ItemId).ToListAsync()).ToHashSet();
            var rng = CryptoRandom.Instance;
            var shuffled = catalog.Champions.Select(c => c.Id).OrderBy(_ => rng.Next()).ToList();
            offer = shuffled.Where(id => !owned.Contains(id)).Concat(shuffled.Where(owned.Contains)).Take(ApologyChoices).ToList();
            wallet.ApologyOffer = System.Text.Json.JsonSerializer.Serialize(offer);
            await db.SaveChangesAsync();
        }
        return new ApologyOfferDto(offer);
    }

    /// <summary>Geste d'excuse : ajoute le champion choisi (parmi les 5 proposés) à la collection, au palier Exalté.</summary>
    public async Task<OpenCapsulesResponse> ClaimApologyAsync(Guid userId, int championId)
    {
        using var _ = await locks.AcquireAsync(userId);
        var wallet = await GetOrCreateWalletAsync(userId);
        if (!wallet.ApologyPending) throw new AppException("Ce cadeau a déjà été récupéré.", 409);
        if (!ParseOffer(wallet.ApologyOffer).Contains(championId)) throw new AppException("Ce champion ne fait pas partie de ton choix.");
        Normalize(wallet);
        var owned = await db.CollectionItems.Where(c => c.UserId == userId).ToDictionaryAsync(c => (c.Kind, c.ItemId));
        var drop = Grant(wallet, owned, userId, CapsuleItemKind.CHAMPION, championId, CapsuleRules.ChampionRarity, false);
        wallet.ApologyPending = false;
        await db.SaveChangesAsync();
        return new OpenCapsulesResponse([drop], ToDto(wallet));
    }

    private static List<int> ParseOffer(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try { return System.Text.Json.JsonSerializer.Deserialize<List<int>>(json) ?? []; }
        catch (System.Text.Json.JsonException) { return []; }
    }

    /// <summary>Ajoute l'objet tiré à la collection (ou le convertit en essence si doublon) et l'inscrit à l'historique.</summary>
    private CapsuleDropDto Grant(CapsuleWallet wallet, Dictionary<(CapsuleItemKind, int), CollectionItem> owned, Guid userId,
        CapsuleItemKind kind, int itemId, Rarity rarity, bool guaranteed)
    {
        var now = clock.GetUtcNow();
        owned.TryGetValue((kind, itemId), out var item);
        var isNew = item is null;
        var essence = 0;
        if (item is null)
        {
            item = new CollectionItem { UserId = userId, Kind = kind, ItemId = itemId, FirstObtainedAt = now };
            db.CollectionItems.Add(item);
            owned[(kind, itemId)] = item;
        }
        else
        {
            essence = CapsuleRules.DuplicateEssence(rarity);
            wallet.Essence += essence;
        }
        item.Count++;
        wallet.SinceEpic = rarity >= Rarity.EPIC ? 0 : wallet.SinceEpic + 1;
        wallet.TotalOpened++;
        db.CapsuleDrops.Add(new CapsuleDrop { UserId = userId, Kind = kind, ItemId = itemId, Rarity = rarity, IsNew = isNew, OpenedAt = now });
        return new CapsuleDropDto(kind, itemId, rarity, isNew, item.Count, essence, guaranteed && rarity >= Rarity.EPIC);
    }

    /// <summary>Échange de l'essence des doublons contre une capsule (standard ou prestige).</summary>
    public async Task<CapsuleStateDto> BuyAsync(Guid userId, CapsuleType type = CapsuleType.STANDARD)
    {
        using var _ = await locks.AcquireAsync(userId);
        var wallet = await GetOrCreateWalletAsync(userId);
        var cost = EssenceCost(type);
        if (wallet.Essence < cost) throw new AppException($"Il faut {cost} essences pour une relique{(type == CapsuleType.PREMIUM ? " prestige" : "")}.", 409);
        Normalize(wallet);
        wallet.Essence -= cost;
        if (type == CapsuleType.PREMIUM) wallet.PremiumStored++; else wallet.Stored++;
        await db.SaveChangesAsync();
        return ToDto(wallet);
    }

    /// <summary>Mode debug (environnement Development uniquement) : ajoute des capsules et de l'essence sans limite.</summary>
    public async Task<CapsuleStateDto> DebugGrantAsync(Guid userId, int count, int essence, int premium, bool apology = false)
    {
        using var _ = await locks.AcquireAsync(userId);
        var wallet = await GetOrCreateWalletAsync(userId);
        Normalize(wallet);
        wallet.Stored = Math.Clamp(wallet.Stored + count, 0, 999);
        wallet.Essence = Math.Max(0, wallet.Essence + essence);
        wallet.PremiumStored = Math.Clamp(wallet.PremiumStored + premium, 0, 999);
        if (apology) { wallet.ApologyPending = true; wallet.ApologyOffer = null; }
        await db.SaveChangesAsync();
        return ToDto(wallet);
    }

    /// <summary>Mode debug : vide la collection, l'historique et le portefeuille.</summary>
    public async Task<CapsuleStateDto> DebugResetAsync(Guid userId)
    {
        using var _ = await locks.AcquireAsync(userId);
        db.CollectionItems.RemoveRange(await db.CollectionItems.Where(c => c.UserId == userId).ToListAsync());
        db.CapsuleDrops.RemoveRange(await db.CapsuleDrops.Where(d => d.UserId == userId).ToListAsync());
        db.CapsuleWallets.RemoveRange(await db.CapsuleWallets.Where(w => w.UserId == userId).ToListAsync());
        await db.SaveChangesAsync();
        return await GetStateAsync(userId);
    }

    public async Task<CollectionResponse> GetCollectionAsync(Guid userId)
    {
        var items = await db.CollectionItems.Where(c => c.UserId == userId).ToListAsync();
        var recent = await db.CapsuleDrops.Where(d => d.UserId == userId).OrderByDescending(d => d.OpenedAt).Take(30).ToListAsync();
        var wallet = await db.CapsuleWallets.AsNoTracking().FirstOrDefaultAsync(w => w.UserId == userId);
        return new CollectionResponse(
            items.Select(i => new OwnedItemDto(i.Kind, i.ItemId, i.Count, i.FirstObtainedAt)).ToList(),
            recent.Select(d => new CapsuleHistoryDto(d.Kind, d.ItemId, d.Rarity, d.IsNew, d.OpenedAt)).ToList(),
            RelicSocialService.ParseRoster(wallet?.Roster), RelicSocialService.ParseTeams(wallet), wallet?.ActiveTeam ?? 0,
            rotation.CurrentDto());
    }

    public CapsuleCatalogDto ToCatalogDto(CapsuleCatalog c)
    {
        return new CapsuleCatalogDto(
            c.Champions.Select(x =>
            {
                var classes = (x.Roles ?? []).Select(Api.Domain.Battle.BattleRules.ParseClass).OfType<Api.Domain.Battle.ChampionClass>().ToArray();
                return new CatalogChampionDto(x.Id, x.Name, x.Alias, x.Roles ?? [],
                    Api.Domain.Battle.Talents.For(x.Alias, classes, x.Spells?.Select(sp => (sp.Name, sp.Icon)).ToList()),
                    Api.Domain.Battle.Profiles.For(x.Alias, classes));
            }).ToList(),
            c.Skins.Select(x => new CatalogSkinDto(x.Id, x.ChampionId, x.Num, x.Name, x.Rarity, x.Lines, x.Legacy, x.LoadPath)).ToList(),
            c.Lines.Select(x => new CatalogLineDto(x.Id, x.Name)).ToList(),
            Enum.GetValues<CapsuleType>().Select(t =>
            {
                var weights = CapsuleRules.WeightsFor(t);
                var total = (double)weights.Values.Sum();
                return new CapsuleOddsDto(t, EssenceCost(t),
                    weights.Select(w => new RarityOddsDto(w.Key, Math.Round(w.Value / total * 100, 2), CapsuleRules.DuplicateEssence(w.Key))).ToList());
            }).ToList(),
            CapsuleRules.PityThreshold, QueenDto(c));
    }

    private QueenPackDto? QueenDto(CapsuleCatalog c)
    {
        var pool = QueenPool(c);
        if (pool.Count == 0) return null;
        var rates = CapsuleRules.RenormalizedRates(CapsuleRules.StandardWeights, pool.Keys.ToHashSet());
        return new QueenPackDto(pool[CapsuleRules.ChampionRarity][0].Id, _o.EssencePerQueen, pool.Values.Sum(v => v.Count),
            rates.Select(r => new RarityOddsDto(r.Key, r.Value, CapsuleRules.DuplicateEssence(r.Key))).ToList());
    }

    public int EssenceCost(CapsuleType type) => type == CapsuleType.PREMIUM ? _o.EssencePerPremium : _o.EssencePerCapsule;

    /// <summary>Stock courant d'un portefeuille (sans l'enregistrer), pour le notificateur.</summary>
    public int AvailableNow(CapsuleWallet wallet) =>
        CapsuleRules.Accrue(wallet.Stored, wallet.AccrualAnchor, clock.GetUtcNow(), _o.MaxStock, _o.Interval).Available;

    /// <summary>Champion ou skin de la rareté tirée ; un doublon est retiré une fois pour favoriser les nouveautés.</summary>
    private static (CapsuleItemKind Kind, int Id) Pick(CapsuleCatalog catalog, Rarity rarity, Dictionary<(CapsuleItemKind, int), CollectionItem> owned)
    {
        (CapsuleItemKind, int) Draw() => rarity == CapsuleRules.ChampionRarity
            ? (CapsuleItemKind.CHAMPION, catalog.Champions[CryptoRandom.Instance.Next(catalog.Champions.Count)].Id)
            : (CapsuleItemKind.SKIN, catalog.SkinsByRarity[rarity].ElementAt(CryptoRandom.Instance.Next(catalog.SkinsByRarity[rarity].Count())).Id);
        var first = Draw();
        return owned.ContainsKey(first) ? Draw() : first;
    }

    private async Task<CapsuleWallet> GetOrCreateWalletAsync(Guid userId)
    {
        var wallet = await db.CapsuleWallets.FirstOrDefaultAsync(w => w.UserId == userId);
        if (wallet is not null) return wallet;
        if (!await db.Users.AnyAsync(u => u.Id == userId)) throw new AppException("Compte introuvable.", 401);
        wallet = new CapsuleWallet { UserId = userId, Stored = _o.WelcomeCapsules, AccrualAnchor = clock.GetUtcNow() };
        db.CapsuleWallets.Add(wallet);
        if (_o.StarterTeam && await GrantStarterTeamAsync(wallet))
            // Enregistrée tout de suite : une ouverture qui suit relit la collection en base (doublon d'une skin offerte).
            await db.SaveChangesAsync();
        return wallet;
    }

    private static readonly System.Text.Json.JsonSerializerOptions RosterJson =
        new(System.Text.Json.JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    /// <summary>
    /// Équipe de départ (<see cref="Api.Domain.Battle.Newcomers.StarterTeam"/>) : un skin COMMON par poste, ajouté à la collection
    /// et placé dans le roster, pour combattre dès l'arrivée. Ignorée si le catalogue n'est pas encore chargé.
    /// </summary>
    private async Task<bool> GrantStarterTeamAsync(CapsuleWallet wallet)
    {
        var catalog = catalogs.Current;
        if (catalog.IsEmpty) return false;
        var skins = catalog.Skins.Select(sk => new Api.Domain.Battle.NewcomerSkin(sk.Id, sk.ChampionId, sk.Rarity)).ToList();
        var team = Api.Domain.Battle.Newcomers.StarterTeam(RotationService.Champions(catalog), skins, new Random(CryptoRandom.Instance.Next()));
        if (team.All(t => t is null)) return false;
        var owned = await db.CollectionItems.Where(c => c.UserId == wallet.UserId && c.Kind == CapsuleItemKind.SKIN)
            .Select(c => c.ItemId).ToListAsync();
        var now = clock.GetUtcNow();
        foreach (var skin in team.OfType<Api.Domain.Battle.NewcomerSkin>().Where(sk => !owned.Contains(sk.Id)))
            db.CollectionItems.Add(new CollectionItem { UserId = wallet.UserId, Kind = CapsuleItemKind.SKIN, ItemId = skin.Id, Count = 1, FirstObtainedAt = now });
        wallet.Roster = System.Text.Json.JsonSerializer.Serialize(
            team.Select(t => t is null ? null : new RosterSlotDto(CapsuleItemKind.SKIN, t.Id)).ToList(), RosterJson);
        return true;
    }

    private void Normalize(CapsuleWallet wallet)
    {
        var (available, anchor) = CapsuleRules.Accrue(wallet.Stored, wallet.AccrualAnchor, clock.GetUtcNow(), _o.MaxStock, _o.Interval);
        wallet.Stored = available;
        wallet.AccrualAnchor = anchor;
    }

    private CapsuleStateDto ToDto(CapsuleWallet w)
    {
        var now = clock.GetUtcNow();
        var nextAt = w.Stored >= _o.MaxStock ? (DateTimeOffset?)null : w.AccrualAnchor + _o.Interval;
        return new CapsuleStateDto(w.Stored, _o.MaxStock, _o.NotifyAt, nextAt, (int)_o.Interval.TotalSeconds,
            w.Essence, _o.EssencePerCapsule, CapsuleRules.PityThreshold - w.SinceEpic, w.TotalOpened, now,
            w.PremiumStored, _o.EssencePerPremium, ApologyPending: w.ApologyPending);
    }
}
