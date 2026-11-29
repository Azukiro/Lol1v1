using Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>
/// Geste d'excuse après la panne de novembre 2026 : 5 reliques prestige et un champion Exalté au choix pour chaque
/// joueur déjà inscrit au mode. Accordé une seule fois, au démarrage, uniquement là où Capsules__OutageApology__Grant=true
/// (le VPS) : jamais sur l'ancienne base Neon. Le marqueur dans app_flags empêche tout second versement, y compris
/// après un redémarrage ; une base recopiée depuis Neon n'a pas le marqueur, donc le geste y est bien versé.
/// </summary>
public static class OutageApology
{
    public const string Flag = "outage-apology-2026-11";

    public static void GrantOnce(AppDbContext db, IConfiguration config, ILogger logger)
    {
        if (!config.GetValue("Capsules:OutageApology:Grant", false)) return;
        // CTE modifiante : marqueur et versement dans la même instruction, donc atomiques.
        var wallets = db.Database.ExecuteSqlRaw("""
            WITH flag AS (INSERT INTO app_flags (key) VALUES ({0}) ON CONFLICT (key) DO NOTHING RETURNING key)
            UPDATE capsule_wallet SET premium_stored = premium_stored + 5, apology_pending = TRUE, version = version + 1
            WHERE EXISTS (SELECT 1 FROM flag)
            """, Flag);
        if (wallets > 0) logger.LogInformation("Geste d'excuse versé à {Count} joueurs", wallets);
    }
}
