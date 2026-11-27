// Skod service worker: makes the app installable and shows an offline page.
// Pages and data are always fetched from the network so bookings are never stale; only static assets are cached.
const CACHE = "skod-v1";
const SHELL = ["/offline.html", "/css/site.css", "/js/htmx.min.js", "/js/app.js", "/icons/icon-192.png", "/icons/icon.svg"];

self.addEventListener("install", (event) => {
    event.waitUntil(caches.open(CACHE).then((cache) => cache.addAll(SHELL)));
    self.skipWaiting();
});

self.addEventListener("activate", (event) => {
    event.waitUntil(
        caches.keys().then((keys) => Promise.all(keys.filter((k) => k !== CACHE).map((k) => caches.delete(k))))
    );
    self.clients.claim();
});

self.addEventListener("fetch", (event) => {
    const request = event.request;
    if (request.method !== "GET") return;
    const url = new URL(request.url);
    if (url.origin !== self.location.origin) return;

    if (request.mode === "navigate") {
        event.respondWith(fetch(request).catch(() => caches.match("/offline.html")));
        return;
    }

    if (SHELL.includes(url.pathname)) {
        // Network first (assets are versioned with ?v=), cached copy when offline.
        event.respondWith(
            fetch(request)
                .then((response) => {
                    const copy = response.clone();
                    caches.open(CACHE).then((cache) => cache.put(url.pathname, copy));
                    return response;
                })
                .catch(() => caches.match(url.pathname))
        );
    }
});
