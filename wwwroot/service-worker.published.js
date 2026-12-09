self.importScripts('./service-worker-assets.js');

const baseUrl = new URL('/naughty-commits/', self.location.origin);
const cachePrefix = 'naughty-commits-';
const cacheName = `${cachePrefix}${self.assetsManifest.version}`;
const assets = self.assetsManifest.assets
    .filter(asset => !/^service-worker(?:\.published)?\.js$/.test(asset.url));
const assetUrls = new Set(assets.map(asset => new URL(asset.url, baseUrl).href));
const indexUrl = new URL('index.html', baseUrl).href;

self.addEventListener('install', event => event.waitUntil((async () => {
    const cache = await caches.open(cacheName);
    await cache.addAll(assets.map(asset => new Request(new URL(asset.url, baseUrl), {
        integrity: asset.hash,
        cache: 'no-cache'
    })));
})()));

self.addEventListener('activate', event => event.waitUntil((async () => {
    const keys = await caches.keys();
    await Promise.all(keys.filter(key => key.startsWith(cachePrefix) && key !== cacheName)
        .map(key => caches.delete(key)));
    await self.clients.claim();
})()));

self.addEventListener('fetch', event => {
    const request = event.request;
    const url = new URL(request.url);
    if (request.method !== 'GET' || url.origin !== baseUrl.origin ||
        !url.pathname.startsWith(baseUrl.pathname)) return;

    if (request.mode === 'navigate') {
        // Keep OAuth callback query parameters on the live request and never cache them.
        event.respondWith((async () => {
            try {
                const response = await fetch(request);
                if (response.ok) return response;
            } catch { }
            return (await caches.open(cacheName)).match(indexUrl);
        })());
    } else if (!url.search && assetUrls.has(url.href)) {
        event.respondWith((async () => (await (await caches.open(cacheName)).match(request))
            || fetch(request))());
    }
});
