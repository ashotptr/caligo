const VERSION = new URL(self.location.href).searchParams.get('v') || 'dev';
const CACHE = `caligo-${VERSION}`;
const SHELL = ['/', '/manifest.webmanifest', '/favicon.svg', '/icon-192.png'];
const PASS = /^\/(api|live|radio|music|mixtape|share|hubs|chat|cgi_bin|caligo|client_refactor|internal|media|vod|hls)(\/|$)/;

const precache = async () => {
  const cache = await caches.open(CACHE);
  await cache.addAll(SHELL);
  const page = await cache.match('/');
  const html = page ? await page.text() : '';
  await cache.addAll([...new Set(html.match(/\/assets\/[^"'\s]+/g) || [])]);
};

const keep = (event, response) => {
  if (response.ok) {
    const copy = response.clone();
    event.waitUntil(caches.open(CACHE).then(cache => cache.put(event.request, copy)));
  }
  return response;
};

self.addEventListener('install', event => {
  event.waitUntil(precache().then(() => self.skipWaiting()));
});

self.addEventListener('activate', event => {
  event.waitUntil(caches.keys()
    .then(names => Promise.all(names.filter(name => name.startsWith('caligo-') && name !== CACHE).map(name => caches.delete(name))))
    .then(() => self.clients.claim()));
});

self.addEventListener('fetch', event => {
  const request = event.request;
  const url = new URL(request.url);

  if (request.method !== 'GET' || url.origin !== self.location.origin || PASS.test(url.pathname) || request.headers.has('range')) {
    return;
  }

  if (request.mode === 'navigate') {
    event.respondWith(fetch(request).catch(() => caches.match('/', { ignoreVary: true })));
    return;
  }

  if (url.pathname.startsWith('/assets/')) {
    event.respondWith(caches.match(request, { ignoreVary: true }).then(hit => hit || fetch(request).then(response => keep(event, response))));
    return;
  }

  if (SHELL.includes(url.pathname)) {
    event.respondWith(fetch(request).catch(() => caches.match(url.pathname, { ignoreVary: true })));
  }
});
