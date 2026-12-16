/* Service worker sólo para recursos estáticos de Conteo Offline.
   No almacena sesiones, HTML de páginas autenticadas ni respuestas de API. */
const CACHE = 'toma-fisica-conteos-static-v7';
const ruta = archivo => new URL(archivo, self.location.href).pathname;
const ARCHIVOS = [
    'offline/conteos.html',
    'offline/conteos.css',
    'js/toma-offline-db.js',
    'js/toma-offline-ui.js',
    'imagenes/lanco.png'
].map(ruta);
self.addEventListener('install', event => {
    event.waitUntil(
        caches.open(CACHE).then(cache => cache.addAll(ARCHIVOS))
            .then(() => self.skipWaiting())
    );
});
self.addEventListener('activate', event => {
    event.waitUntil(
        caches.keys().then(keys => Promise.all(
            keys.filter(k => k.startsWith('toma-fisica-conteos-static-') && k !== CACHE)
                .map(k => caches.delete(k))
        )).then(() => self.clients.claim())
    );
});
self.addEventListener('fetch', event => {
    if (event.request.method !== 'GET') return;
    const url = new URL(event.request.url);
    if (url.origin !== self.location.origin || !ARCHIVOS.includes(url.pathname)) return;
    event.respondWith(
        caches.open(CACHE).then(async cache => {
            const guardado = await cache.match(url.pathname);
            if (guardado) return guardado;
            return fetch(event.request);
        })
    );
});
