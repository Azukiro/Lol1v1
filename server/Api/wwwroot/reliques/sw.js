// Service worker des reliques : coquille hors ligne, cache des illustrations, notifications push.
// __BUILD__ est remplacé au déploiement (Dockerfile) : chaque version a son propre cache de coquille.
const SHELL = 'capsules-shell-v6-__BUILD__';
const ART = 'capsules-art-v1';
const SHELL_FILES = ['./', 'index.html', 'app.css', 'app.js', 'icon.svg', 'manifest.webmanifest', 'icons/icon-192.png'];
const ART_HOSTS = ['ddragon.leagueoflegends.com', 'raw.communitydragon.org'];
const ART_MAX = 400;
const BASE = new URL(self.registration.scope).pathname;
const SHARED = /^\/(api|hubs|health|updates|download)(\/|$)/;

self.addEventListener('install', (e) => {
  // cache: 'reload' : la nouvelle coquille vient du réseau, pas du cache HTTP du navigateur.
  e.waitUntil(caches.open(SHELL).then((c) => c.addAll(SHELL_FILES.map((f) => new Request(f, { cache: 'reload' })))).then(() => self.skipWaiting()));
});

self.addEventListener('activate', (e) => {
  e.waitUntil(caches.keys()
    .then((keys) => Promise.all(keys.filter((k) => k !== SHELL && k !== ART).map((k) => caches.delete(k))))
    .then(() => self.clients.claim()));
});

self.addEventListener('fetch', (e) => {
  const url = new URL(e.request.url);
  if (e.request.method !== 'GET') return;
  // Illustrations : cache d'abord, nombre d'entrées plafonné.
  if (ART_HOSTS.includes(url.hostname)) {
    e.respondWith(caches.open(ART).then(async (cache) => {
      const hit = await cache.match(e.request);
      if (hit) return hit;
      const res = await fetch(e.request);
      if (res.ok || res.type === 'opaque') {
        cache.put(e.request, res.clone());
        cache.keys().then((keys) => keys.length > ART_MAX && Promise.all(keys.slice(0, keys.length - ART_MAX).map((k) => cache.delete(k))));
      }
      return res;
    }));
    return;
  }
  // Coquille de l'app : servie tout de suite depuis le cache, mise à jour en arrière-plan pour la prochaine ouverture.
  // Au réveil du serveur (plan gratuit : jusqu'à une minute), l'app s'affiche quand même. L'API n'est jamais mise en cache.
  // Base de l'app = scope du service worker : /reliques/ sur l'ancien site, / sur reliques.azukiro.fr.
  // L'API et les routes partagées ne passent jamais par le cache.
  if (url.origin === location.origin && url.pathname.startsWith(BASE) && !SHARED.test(url.pathname)) {
    e.respondWith(caches.open(SHELL).then(async (cache) => {
      const hit = await cache.match(e.request, { ignoreSearch: true });
      const network = fetch(e.request).then((res) => {
        if (res.ok) cache.put(e.request, res.clone());
        return res;
      });
      if (hit) {
        e.waitUntil(network.catch(() => {}));
        return hit;
      }
      return network.catch(() => cache.match('index.html'));
    }));
  }
});

self.addEventListener('push', (e) => {
  let data = {};
  try { data = e.data ? e.data.json() : {}; } catch { data = { body: e.data?.text() }; }
  e.waitUntil(self.registration.showNotification(data.title || 'Reliques', {
    body: data.body || 'Tes reliques t\'attendent.',
    icon: 'icons/icon-192.png',
    badge: 'icons/badge-96.png',
    tag: data.tag || 'reliques',
    renotify: true,
    data: { url: data.url || self.registration.scope },
  }));
});

self.addEventListener('notificationclick', (e) => {
  e.notification.close();
  const target = new URL(e.notification.data?.url || self.registration.scope, self.location.origin).href;
  e.waitUntil(self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((wins) => {
    const win = wins.find((w) => w.url.startsWith(self.registration.scope));
    return win ? win.focus() : self.clients.openWindow(target);
  }));
});
