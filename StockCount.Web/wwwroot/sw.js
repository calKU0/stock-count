/* Service worker: fast start and an offline screen. API data always comes from the network. */
'use strict';

var CACHE = 'inw-v3';
var SCOPE = self.registration.scope;
var PRECACHE = ['offline.html', 'img/logo.png', 'img/favicon.png', 'img/app/icon-192.png', 'manifest.webmanifest']
    .map(function (p) { return new URL(p, SCOPE).href; });

self.addEventListener('install', function (e) {
    e.waitUntil(caches.open(CACHE).then(function (c) { return c.addAll(PRECACHE); }).then(function () { return self.skipWaiting(); }));
});

self.addEventListener('activate', function (e) {
    e.waitUntil(
        caches.keys()
            .then(function (keys) { return Promise.all(keys.filter(function (k) { return k !== CACHE; }).map(function (k) { return caches.delete(k); })); })
            .then(function () { return self.clients.claim(); })
    );
});

self.addEventListener('fetch', function (e) {
    var request = e.request;
    if (request.method !== 'GET') return;
    var url = new URL(request.url);
    if (url.origin !== self.location.origin) return;
    if (url.pathname.indexOf('/api/') >= 0) return;

    // Pages: network first, offline screen when there is no connection
    if (request.mode === 'navigate') {
        e.respondWith(fetch(request).catch(function () {
            return caches.match(new URL('offline.html', SCOPE).href);
        }));
        return;
    }

    // Static files: stale-while-revalidate
    if (/\/(css|js|img)\//.test(url.pathname) || /\.(webmanifest|png|svg|woff2?)$/.test(url.pathname)) {
        e.respondWith(caches.open(CACHE).then(function (cache) {
            return cache.match(request).then(function (cached) {
                var fresh = fetch(request).then(function (response) {
                    if (response.ok) {
                        cache.put(request, response.clone());
                        deleteOldVersions(cache, url);
                    }
                    return response;
                }).catch(function () { return cached; });
                return cached || fresh;
            });
        }));
    }
});

// Files versioned with ?v=hash (asp-append-version): drop older versions once a new one is cached
function deleteOldVersions(cache, url) {
    if (!url.search) return;
    cache.keys().then(function (keys) {
        keys.forEach(function (k) {
            var u = new URL(k.url);
            if (u.pathname === url.pathname && u.search !== url.search) cache.delete(k);
        });
    });
}
