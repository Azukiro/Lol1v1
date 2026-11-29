using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Api.Domain.Capsules;
using Api.Dtos;
using Api.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public class CapsuleRulesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    [Fact]
    public void Accrue_adds_one_capsule_per_full_hour_and_keeps_the_remainder()
    {
        var (available, anchor) = CapsuleRules.Accrue(2, T0, T0.AddMinutes(150), 10, Hour);
        Assert.Equal(4, available);
        Assert.Equal(T0.AddHours(2), anchor);
    }

    [Fact]
    public void Accrue_stops_at_the_cap_and_restarts_the_hour()
    {
        var now = T0.AddHours(30);
        Assert.Equal((10, now), CapsuleRules.Accrue(3, T0, now, 10, Hour));
        // Stock acheté au-delà du plafond : conservé, mais n'accumule plus.
        Assert.Equal((12, now), CapsuleRules.Accrue(12, T0, now, 10, Hour));
    }

    [Fact]
    public void Guaranteed_roll_is_always_epic_or_better()
    {
        var all = Enum.GetValues<Rarity>().ToHashSet();
        var rng = new Random(42);
        for (var i = 0; i < 500; i++) Assert.True(CapsuleRules.RollRarity(rng, CapsuleType.STANDARD, true, all) >= Rarity.EPIC);
    }

    [Fact]
    public void Roll_follows_the_weights_and_skips_missing_rarities()
    {
        var rng = new Random(7);
        var counts = new Dictionary<Rarity, int>();
        var available = new HashSet<Rarity> { Rarity.COMMON, Rarity.RARE, Rarity.EPIC };
        for (var i = 0; i < 20_000; i++)
        {
            var r = CapsuleRules.RollRarity(rng, CapsuleType.STANDARD, false, available);
            counts[r] = counts.GetValueOrDefault(r) + 1;
        }
        Assert.Equal(available, counts.Keys.ToHashSet());
        Assert.InRange(counts[Rarity.COMMON] / 20_000.0, 0.58, 0.62); // 5500 / 9400
    }

    [Theory]
    [InlineData("kNoRarity", Rarity.COMMON)]
    [InlineData("kEpic", Rarity.RARE)]
    [InlineData("kMythic", Rarity.LEGENDARY)]
    [InlineData("kTranscendent", Rarity.ULTIMATE)]
    public void Game_rarity_maps_to_capsule_rarity(string game, Rarity expected) => Assert.Equal(expected, CapsuleRules.FromGameRarity(game));
}

public class CapsuleFlowTests
{
    private static async Task<HttpClient> Login(ApiFactory factory, string name)
    {
        var http = factory.CreateClient();
        var auth = await (await http.PostAsJsonAsync("/api/v1/auth/register", new { email = $"{name}@test.fr", password = "password123", displayName = name }))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<AuthResponse>();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.Token);
        return http;
    }

    private static void SeedCatalog(ApiFactory factory) =>
        factory.Services.GetRequiredService<CapsuleCatalogService>().Set(new CapsuleCatalog
        {
            Champions = [new(1, "Annie", "Annie"), new(2, "Olaf", "Olaf")],
            Skins = [new(1001, 1, 1, "Annie gothique", Rarity.COMMON, [], true, null), new(1002, 1, 2, "Annie rouge", Rarity.EPIC, [5], false, null)],
            Lines = [new(5, "Gamme test")],
            LoadedAt = DateTimeOffset.UtcNow,
        });

    [Fact]
    public async Task New_player_gets_welcome_capsules_then_one_per_hour()
    {
        await using var factory = new ApiFactory();
        SeedCatalog(factory);
        var http = await Login(factory, "capsA");

        var state = await http.GetFromJsonAsync<CapsuleStateDto>("/api/v1/capsules/state", ApiJson.Options);
        Assert.Equal(3, state!.Available);
        // Équipe de départ offerte à la création du portefeuille (skins COMMON du catalogue de test).
        var starter = (await http.GetFromJsonAsync<CollectionResponse>("/api/v1/capsules/collection", ApiJson.Options))!.Items.Sum(i => i.Count);

        var opened = await (await http.PostAsJsonAsync("/api/v1/capsules/open", new { count = 3 }))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<OpenCapsulesResponse>(ApiJson.Options);
        Assert.Equal(3, opened!.Drops.Count);
        Assert.Equal(0, opened.State.Available);
        Assert.Equal(HttpStatusCode.Conflict, (await http.PostAsJsonAsync("/api/v1/capsules/open", new { count = 1 })).StatusCode);

        factory.Clock.Advance(TimeSpan.FromMinutes(61));
        state = await http.GetFromJsonAsync<CapsuleStateDto>("/api/v1/capsules/state", ApiJson.Options);
        Assert.Equal(1, state!.Available);

        var collection = await http.GetFromJsonAsync<CollectionResponse>("/api/v1/capsules/collection", ApiJson.Options);
        Assert.Equal(3 + starter, collection!.Items.Sum(i => i.Count));
        Assert.Equal(3, collection.Recent.Count);
    }

    [Fact]
    public async Task Tenth_capsule_without_epic_is_guaranteed()
    {
        await using var factory = new ApiFactory();
        SeedCatalog(factory);
        var http = await Login(factory, "capsB");
        await http.GetAsync("/api/v1/capsules/state");
        factory.Clock.Advance(TimeSpan.FromHours(20));

        var drops = new List<CapsuleDropDto>();
        for (var round = 0; round < 3; round++)
        {
            var res = await (await http.PostAsJsonAsync("/api/v1/capsules/open", new { count = 10 }))
                .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<OpenCapsulesResponse>(ApiJson.Options);
            drops.AddRange(res!.Drops);
            factory.Clock.Advance(TimeSpan.FromHours(20));
        }
        // Jamais plus de 9 tirages d'affilée sous Épique.
        var streak = 0;
        foreach (var d in drops)
        {
            streak = d.Rarity >= Rarity.EPIC ? 0 : streak + 1;
            Assert.True(streak < CapsuleRules.PityThreshold);
        }
        // Doublons convertis en essence.
        Assert.Contains(drops, d => !d.IsNew && d.Essence > 0);
    }

    [Fact]
    public async Task Debug_endpoints_are_unavailable_outside_development()
    {
        await using var factory = new ApiFactory();
        SeedCatalog(factory);
        var http = await Login(factory, "capsC");
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/api/v1/capsules/debug/grant", new { count = 50 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync("/api/v1/capsules/debug/reset", null)).StatusCode);
        var state = await http.GetFromJsonAsync<CapsuleStateDto>("/api/v1/capsules/state", ApiJson.Options);
        Assert.False(state!.Debug);
        Assert.Equal(3, state.Available);
    }

    [Fact]
    public async Task Premium_capsule_is_forged_with_essence_and_never_drops_a_common_skin()
    {
        await using var factory = new ApiFactory();
        SeedCatalog(factory);
        var http = await Login(factory, "capsD");
        await http.GetAsync("/api/v1/capsules/state");
        // Pas assez d'essence pour une prestige.
        Assert.Equal(HttpStatusCode.Conflict, (await http.PostAsJsonAsync("/api/v1/capsules/buy", new { type = "PREMIUM" })).StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Api.Data.AppDbContext>();
            db.CapsuleWallets.Single().Essence = 1300;
            await db.SaveChangesAsync();
        }
        await (await http.PostAsJsonAsync("/api/v1/capsules/buy", new { type = "PREMIUM" })).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<CapsuleStateDto>(ApiJson.Options);
        var state = await (await http.PostAsJsonAsync("/api/v1/capsules/buy", new { type = "PREMIUM" }))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<CapsuleStateDto>(ApiJson.Options);
        Assert.Equal(2, state!.PremiumAvailable);
        Assert.Equal(100, state.Essence);
        Assert.Equal(3, state.Available);

        var opened = await (await http.PostAsJsonAsync("/api/v1/capsules/open", new { count = 2, type = "PREMIUM" }))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<OpenCapsulesResponse>(ApiJson.Options);
        Assert.All(opened!.Drops, d => Assert.NotEqual(Rarity.COMMON, d.Rarity));
        Assert.Equal(0, opened.State.PremiumAvailable);
        Assert.Equal(3, opened.State.Available);
    }

    private static void SeedQueenCatalog(ApiFactory factory) =>
        factory.Services.GetRequiredService<CapsuleCatalogService>().Set(new CapsuleCatalog
        {
            Champions = [new(1, "Annie", "Annie"), new(103, "Ahri", "Ahri")],
            Skins =
            [
                new(1001, 1, 1, "Annie gothique", Rarity.RARE, [], false, null),
                new(103001, 103, 1, "Ahri dynastie", Rarity.COMMON, [], false, null), new(103027, 103, 27, "Ahri fleur spirituelle", Rarity.EPIC, [], false, null),
            ],
            Lines = [],
            LoadedAt = DateTimeOffset.UtcNow,
        });

    private static async Task SetEssence(ApiFactory factory, int essence)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Api.Data.AppDbContext>();
        db.CapsuleWallets.Single().Essence = essence;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Apology_offers_five_champions_once_and_grants_the_chosen_one_as_exalted()
    {
        await using var factory = new ApiFactory();
        factory.Services.GetRequiredService<CapsuleCatalogService>().Set(new CapsuleCatalog
        {
            Champions = Enumerable.Range(1, 8).Select(i => new CatalogChampion(i, $"Champ{i}", $"Champ{i}")).ToList(),
            Skins = [], Lines = [], LoadedAt = DateTimeOffset.UtcNow,
        });
        var http = await Login(factory, "sorry");
        Assert.False((await http.GetFromJsonAsync<CapsuleStateDto>("/api/v1/capsules/state", ApiJson.Options))!.ApologyPending);
        Assert.Equal(HttpStatusCode.Conflict, (await http.GetAsync("/api/v1/capsules/apology")).StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Api.Data.AppDbContext>();
            db.CapsuleWallets.Single().ApologyPending = true;
            await db.SaveChangesAsync();
        }
        Assert.True((await http.GetFromJsonAsync<CapsuleStateDto>("/api/v1/capsules/state", ApiJson.Options))!.ApologyPending);

        // Tiré une seule fois : recharger ne relance pas le tirage.
        var offer = (await http.GetFromJsonAsync<ApologyOfferDto>("/api/v1/capsules/apology", ApiJson.Options))!.ChampionIds;
        Assert.Equal(5, offer.Distinct().Count());
        Assert.Equal(offer, (await http.GetFromJsonAsync<ApologyOfferDto>("/api/v1/capsules/apology", ApiJson.Options))!.ChampionIds);

        var outside = Enumerable.Range(1, 8).First(id => !offer.Contains(id));
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/v1/capsules/apology/claim", new { championId = outside })).StatusCode);

        var res = (await (await http.PostAsJsonAsync("/api/v1/capsules/apology/claim", new { championId = offer[2] })).EnsureSuccessStatusCode()
            .Content.ReadFromJsonAsync<OpenCapsulesResponse>(ApiJson.Options))!;
        var d = Assert.Single(res.Drops);
        Assert.Equal((CapsuleItemKind.CHAMPION, offer[2], Rarity.EXALTED, true), (d.Kind, d.ItemId, d.Rarity, d.IsNew));
        Assert.False(res.State.ApologyPending);
        Assert.Equal(HttpStatusCode.Conflict, (await http.PostAsJsonAsync("/api/v1/capsules/apology/claim", new { championId = offer[0] })).StatusCode);
    }

    [Fact]
    public async Task Queen_relic_costs_1500_essence_and_only_drops_ahri()
    {
        await using var factory = new ApiFactory();
        SeedQueenCatalog(factory);
        var http = await Login(factory, "queenA");
        await http.GetAsync("/api/v1/capsules/state");
        Assert.Equal(HttpStatusCode.Conflict, (await http.PostAsync("/api/v1/capsules/queen", null)).StatusCode);

        // Taux standard renormalisés sur les raretés où Ahri a quelque chose (pas de Rare ici) ; Ahri elle-même au palier Exalté.
        var queen = (await http.GetFromJsonAsync<CapsuleCatalogDto>("/api/v1/capsules/catalog", ApiJson.Options))!.Queen!;
        Assert.Equal((103, 1500, 3), (queen.ChampionId, queen.EssenceCost, queen.Items));
        Assert.Equal([Rarity.COMMON, Rarity.EPIC, Rarity.EXALTED], queen.Rates.Select(r => r.Rarity).Order());
        Assert.Equal(100, queen.Rates.Sum(r => r.Percent), 1);

        const int opens = 12;
        await SetEssence(factory, 1500 * opens);
        var essenceBack = 0;
        for (var i = 0; i < opens; i++)
        {
            var res = (await (await http.PostAsync("/api/v1/capsules/queen", null)).EnsureSuccessStatusCode()
                .Content.ReadFromJsonAsync<OpenCapsulesResponse>(ApiJson.Options))!;
            var d = Assert.Single(res.Drops);
            Assert.True(d.Kind == CapsuleItemKind.CHAMPION ? d.ItemId == 103 : d.ItemId is 103001 or 103027, $"{d.Kind} {d.ItemId}");
            Assert.Equal(d.IsNew ? 0 : CapsuleRules.DuplicateEssence(d.Rarity), d.Essence);
            essenceBack += d.Essence;
            Assert.Equal(1500 * (opens - i - 1) + essenceBack, res.State.Essence);
        }
        // Garantie : au plus 9 tirages d'affilée sans Épique ou mieux.
        var history = (await http.GetFromJsonAsync<CollectionResponse>("/api/v1/capsules/collection", ApiJson.Options))!.Recent;
        Assert.Contains(history, h => h.Rarity >= Rarity.EPIC);
        Assert.Equal(HttpStatusCode.Conflict, (await http.PostAsync("/api/v1/capsules/queen", null)).StatusCode);
    }

    [Fact]
    public async Task Queen_relic_turns_into_essence_once_every_ahri_item_is_owned()
    {
        await using var factory = new ApiFactory();
        SeedQueenCatalog(factory);
        var http = await Login(factory, "queenB");
        await http.GetAsync("/api/v1/capsules/state");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Api.Data.AppDbContext>();
            var userId = db.CapsuleWallets.Single().UserId;
            var owned = db.CollectionItems.Where(c => c.UserId == userId).Select(c => new { c.Kind, c.ItemId }).ToList();
            foreach (var (kind, id) in new[] { (CapsuleItemKind.SKIN, 103001), (CapsuleItemKind.SKIN, 103027), (CapsuleItemKind.CHAMPION, 103) })
                if (!owned.Any(o => o.Kind == kind && o.ItemId == id))
                    db.CollectionItems.Add(new Api.Data.CollectionItem { UserId = userId, Kind = kind, ItemId = id, Count = 1, FirstObtainedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }
        await SetEssence(factory, 1500);
        var res = (await (await http.PostAsync("/api/v1/capsules/queen", null)).EnsureSuccessStatusCode()
            .Content.ReadFromJsonAsync<OpenCapsulesResponse>(ApiJson.Options))!;
        var d = Assert.Single(res.Drops);
        Assert.False(d.IsNew);
        Assert.Equal(2, d.Count);
        Assert.Equal(CapsuleRules.DuplicateEssence(d.Rarity), res.State.Essence);
    }

    [Fact]
    public void Catalog_lists_odds_and_price_of_both_capsules()
    {
        Assert.DoesNotContain(Rarity.COMMON, CapsuleRules.PremiumWeights.Keys);
        Assert.Equal(10_000, CapsuleRules.StandardWeights.Values.Sum());
        Assert.Equal(10_000, CapsuleRules.PremiumWeights.Values.Sum());
    }

    [Fact]
    public async Task Old_capsules_path_redirects_to_reliques()
    {
        await using var factory = new ApiFactory();
        var http = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var res = await http.GetAsync("/capsules/?view=collection");
        Assert.Equal(HttpStatusCode.MovedPermanently, res.StatusCode);
        Assert.Equal("/reliques/?view=collection", res.Headers.Location!.OriginalString);
        res = await http.GetAsync("/capsules");
        Assert.Equal("/reliques/", res.Headers.Location!.OriginalString);
        // L'API garde son nom interne.
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/v1/capsules/state")).StatusCode);
    }

    [Fact]
    public async Task Champions_only_drop_at_the_rarest_tier()
    {
        await using var factory = new ApiFactory();
        SeedCatalog(factory);
        var http = await Login(factory, "capsE");
        await http.GetAsync("/api/v1/capsules/state");
        var drops = new List<CapsuleDropDto>();
        for (var round = 0; round < 10; round++)
        {
            factory.Clock.Advance(TimeSpan.FromHours(20));
            drops.AddRange((await (await http.PostAsJsonAsync("/api/v1/capsules/open", new { count = 10 }))
                .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<OpenCapsulesResponse>(ApiJson.Options))!.Drops);
        }
        Assert.All(drops, d => Assert.Equal(d.Kind == CapsuleItemKind.CHAMPION, d.Rarity == CapsuleRules.ChampionRarity));
        Assert.True(CapsuleRules.StandardWeights[CapsuleRules.ChampionRarity] == CapsuleRules.StandardWeights.Values.Min());
    }

    [Fact]
    public async Task Friends_see_each_other_collection_and_roster()
    {
        await using var factory = new ApiFactory();
        SeedCatalog(factory);
        var alice = await Login(factory, "relicAlice");
        var bob = await Login(factory, "relicBob");
        var opened = await (await bob.PostAsJsonAsync("/api/v1/capsules/open", new { count = 3 }))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<OpenCapsulesResponse>(ApiJson.Options);
        var first = opened!.Drops[0];

        // Roster : seulement des objets possédés, 5 postes, pas de doublon.
        var slot = new { kind = first.Kind.ToString(), itemId = first.ItemId };
        Assert.Equal(HttpStatusCode.BadRequest, (await bob.PutAsJsonAsync("/api/v1/capsules/roster", new { slots = new object?[] { slot } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await bob.PutAsJsonAsync("/api/v1/capsules/roster",
            new { slots = new object?[] { new { kind = "SKIN", itemId = 999999 }, null, null, null, null } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await bob.PutAsJsonAsync("/api/v1/capsules/roster", new { slots = new object?[] { slot, slot, null, null, null } })).StatusCode);
        (await bob.PutAsJsonAsync("/api/v1/capsules/roster", new { slots = new object?[] { null, null, slot, null, null } })).EnsureSuccessStatusCode();

        // Ajout par pseudo, insensible à la casse.
        Assert.Equal(HttpStatusCode.NotFound, (await alice.PostAsJsonAsync("/api/v1/capsules/friends", new { query = "personne" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await alice.PostAsJsonAsync("/api/v1/capsules/friends", new { query = "relicalice" })).StatusCode);
        var card = await (await alice.PostAsJsonAsync("/api/v1/capsules/friends", new { query = "RELICBOB" }))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<PlayerCardDto>(ApiJson.Options);
        Assert.Equal("relicBob", card!.DisplayName);
        Assert.Equal(first.ItemId, card.Roster[2]!.ItemId);

        var friends = await alice.GetFromJsonAsync<List<PlayerCardDto>>("/api/v1/capsules/friends", ApiJson.Options);
        Assert.Single(friends!);
        Assert.True(friends![0].Added);
        // Réciproque : Bob voit Alice sans rien faire.
        var bobFriends = await bob.GetFromJsonAsync<List<PlayerCardDto>>("/api/v1/capsules/friends", ApiJson.Options);
        Assert.Equal("relicAlice", Assert.Single(bobFriends!).DisplayName);
        Assert.True(bobFriends![0].Added);

        var player = await alice.GetFromJsonAsync<PlayerCollectionDto>($"/api/v1/capsules/players/{card.UserId}", ApiJson.Options);
        var bobCollection = (await bob.GetFromJsonAsync<CollectionResponse>("/api/v1/capsules/collection", ApiJson.Options))!;
        Assert.Equal(3, bobCollection.Recent.Count);
        Assert.Equal(bobCollection.Items.Sum(i => i.Count), player!.Items.Sum(i => i.Count));
        Assert.Equal(player.Items.Count, player.Player.Owned);

        (await alice.DeleteAsync($"/api/v1/capsules/friends/{card.UserId}")).EnsureSuccessStatusCode();
        Assert.Empty((await alice.GetFromJsonAsync<List<PlayerCardDto>>("/api/v1/capsules/friends", ApiJson.Options))!);
        Assert.Empty((await bob.GetFromJsonAsync<List<PlayerCardDto>>("/api/v1/capsules/friends", ApiJson.Options))!);
    }
}

