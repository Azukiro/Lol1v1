# Migration vers Forge (VPS OVH)

Objectif : passer de Render + Neon au VPS Forge (`https://duelyst.azukiro.fr`), avec les mêmes composantes et
les mêmes données pour tous les joueurs.

## Ce qui change, ce qui reste

| Composante | Aujourd'hui | Sur Forge |
|---|---|---|
| API .NET 8 + SignalR + PWA reliques + vitrine | Render (Docker, plan gratuit) | Dokploy, même image `server/Dockerfile`, port 8080 |
| Base PostgreSQL | Neon (veille, quota CU) | base `duelyst` sur `forge-postgres`, sans veille ni quota |
| Flux de mise à jour du launcher `/updates` | embarqué dans l'image | identique |
| Build de l'image | Render, à chaque push sur `dev` | `.github/workflows/deploy-api.yml` → `ghcr.io/azukiro/forge-duelyst` → webhook Dokploy |
| Releases du launcher | `release-client.yml` | identique, relance aussi `deploy-api.yml` |
| Comptes, JWT, clés VAPID | variables Render | mêmes valeurs, variables Dokploy |
| Maintien en éveil (KeepAwake, keepalive.yml) | nécessaire | inutile (inactif hors Render) |
| Sauvegardes | Neon | `infra/scripts/backup.sh` de Forge (toutes les bases, chaque nuit) |

**Deux sites, un serveur** : `https://duelyst.azukiro.fr` (vitrine, launcher, `/updates`) et
`https://reliques.azukiro.fr` (PWA des reliques servie à la racine, `Hosting__ReliquesUrl`). Même API, même base,
mêmes comptes. Les anciens liens `/reliques/…` redirigent vers le site des reliques.

**Geste d'excuse** (5 reliques prestige + un Exalté au choix) : versé une seule fois par l'API au premier démarrage
hors maintenance sur le VPS (`Capsules__OutageApology__Grant=true`, marqueur dans `app_flags`), jamais sur Neon.

Côté Forge, Duelyst est une **app externe** (`apps/duelyst/forge.json` du dépôt forge) : Forge gère la base,
l'app Dokploy, le domaine et le webhook ; le code reste ici.

## 1. Préparation (aucun impact pour les joueurs)

1. **Secrets** : dans `~/.forge/secrets.env`, ajoute toi-même (valeurs copiées depuis Render → Environment et Neon) :
   - `JWT_KEY_DUELYST` = `Jwt__Key` de Render (la même : sinon tout le monde est déconnecté) ;
   - `VAPID_PUBLIC_KEY_DUELYST`, `VAPID_PRIVATE_KEY_DUELYST` = `Capsules__Vapid__*` de Render (sinon les abonnements push sont perdus) ;
   - `IMPORT_URL_DUELYST` = chaîne Neon (URL `postgresql://…` ou chaîne Npgsql de Render ; hôte direct, sans `-pooler`).
   Si Render a d'autres variables ajoutées à la main (réglages `Capsules__*`, `Battles__*`, `Riot__ApiKey`…),
   ajoute-les au bloc `external.env` de `apps/duelyst/forge.json`.
2. **DNS** : `duelyst.azukiro.fr` doit pointer vers le VPS (déjà le cas si `*.azukiro.fr` est en wildcard).
3. **Provisionnement**, depuis `C:\Users\Azuki\Desktop\forge` (Tailscale actif) :
   ```powershell
   bun infra/scripts/provision-app.ts duelyst
   ```
   puis, toi-même (jeton GHCR) :
   ```powershell
   bun infra/scripts/set-pull-token.ts duelyst
   ```
   Le premier script crée la base, l'app Dokploy (image, variables, HTTPS) et le secret `DOKPLOY_HOOK_DUELYST` dans ce dépôt.
4. **Premier déploiement** : push sur `dev` (ou lance « Deploy API (VPS) » à la main). L'API démarre sur une base vide.
5. **Répétition de la copie**, avant de planifier la bascule (Render continue de tourner normalement, Neon n'est que lu) :
   ```powershell
   bun infra/scripts/import-db.ts duelyst --replace
   ```
   Le script arrête l'app, recopie Neon, compare le nombre de lignes de chaque table, puis la redémarre.
   Vérifie `https://duelyst.azukiro.fr/health`, la connexion aux reliques, et un launcher local :
   `$env:API_URL="https://duelyst.azukiro.fr"; npm run dev` dans `client/`.

> Neon doit avoir du quota de calcul pour le dump (quelques minutes). S'il est épuisé, attends la remise à zéro
> mensuelle ou passe temporairement sur une offre payante.

## 2. Bascule automatique : 1er décembre 2026 à 00h30 (heure de Paris)

La bascule tourne **sur le VPS** (minuteur systemd), même si ton PC est éteint.

**Avant le 30 novembre au soir** :
1. Pousse ce dépôt sur `dev` : Render doit déjà tourner avec le mode déménagé, la maintenance et l'avis dans la PWA.
2. Ajoute dans `~/.forge/secrets.env` :
   - `RENDER_API_KEY` : Render → Account Settings → API Keys ;
   - `RENDER_SERVICE_ID_DUELYST` : l'identifiant `srv-…` du service, dans l'URL du dashboard ;
   - `GH_CUTOVER_TOKEN_DUELYST` : jeton GitHub *fine-grained*, dépôt `Azukiro/Lol1v1` uniquement, permissions
     **Actions** et **Variables** en lecture/écriture, expiration courte (7 jours suffisent).
3. Depuis `C:\Users\Azuki\Desktop\forge` :
   ```powershell
   bun infra/scripts/schedule-duelyst-cutover.ts
   ```
   Le site Forge passe en maintenance, le script et ses secrets sont copiés sur le VPS (root, 600), et le minuteur
   est posé. Une vérification à blanc s'affiche : tout doit être OK, sauf éventuellement Neon (voir plus bas).

**Ce qui se passe à 00h30**, puis toutes les 6 h (06h30, 12h30, 18h30…) tant que ce n'est pas fini. Chaque essai
reprend à l'étape où le précédent s'est arrêté.
1. **Ancien site gelé** : `Hosting__MovedTo` est posé sur Render, puis le service redéploie. Les pages de l'ancienne
   adresse affichent « Duelyst change d'adresse » avec l'adresse Forge, et la PWA installée affiche le même avis.
   L'API répond 503 avec la nouvelle adresse dans le message. Neon n'est plus modifié. `/updates` et `/download`
   restent servis.
2. **Copie de Neon** vers la base `duelyst`, puis comparaison du nombre de lignes de chaque table. Si Neon est
   injoignable ou si un compte diffère, rien n'est validé : le site Forge reste en maintenance, nouvel essai dans 6 h.
3. **Fin de la maintenance** : la variable est retirée dans Dokploy et l'app redéployée. Le site revient tout seul :
   la page de maintenance se recharge chaque minute, et la PWA ouverte vérifie toutes les 30 s puis se recharge.
4. **Launchers** : la variable GitHub `API_URL` passe à `https://duelyst.azukiro.fr` et « Release client Windows »
   est lancé. Les launchers installés récupèrent cette version sur l'ancien `/updates` (au démarrage puis toutes
   les 30 min) et l'installent à la fermeture ou via « Redémarrer ». Le minuteur se désactive ensuite.

Suivi :
```powershell
bun infra/scripts/schedule-duelyst-cutover.ts --status
```
Annuler (avant 00h30, ou pour arrêter les essais) :
```powershell
bun infra/scripts/schedule-duelyst-cutover.ts --cancel
```

**Neon** : 00h30 à Paris correspond à 23h30 UTC le 30 novembre. Si le quota Neon est épuisé et ne se remet à zéro
qu'au 1er du mois en UTC, le premier essai échoue proprement et celui de 06h30 passe.

**PWA des reliques** : chaque joueur se reconnecte une fois sur la nouvelle adresse (stockage par domaine) et
réinstalle l'icône. Les jetons et les clés push étant les mêmes, les notifications continuent. Réactiver les
notifications sur la nouvelle adresse peut créer un doublon jusqu'à l'expiration de l'ancien abonnement.

**Retour arrière** avant l'étape 4 : `--cancel`, retire `Hosting__MovedTo` sur Render (Neon n'a pas été modifié)
et remets `Hosting__Maintenance=true` dans Dokploy. Après l'étape 4 : republie un launcher avec l'ancienne
`API_URL`, après avoir recopié les données dans l'autre sens.

## 3. Après la bascule (au moins 2 semaines plus tard)

Garde Render en mode déménagé le temps que tous les launchers aient fait leur mise à jour. Ensuite :
- supprime le service Render, `render.yaml`, `.github/workflows/keepalive.yml`, l'étape Render de `release-client.yml`
  et `Services/KeepAwake.cs` ;
- archive un dernier dump Neon, puis supprime le projet Neon ;
- mets à jour `CONFIGURATION-EXTERNE.md` (§5, §6, §11.2) et la liste des sous-traitants RGPD (OVH au lieu de Render/Neon).
