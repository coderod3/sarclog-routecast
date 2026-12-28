const store = 'routecast'
const scope = self.registration.scope

self.addEventListener('install', (event) => {
  self.skipWaiting()
  event.waitUntil(save())
})
self.addEventListener('activate', (event) => event.waitUntil(self.clients.claim()))

async function save() {
  const page = await fetch(scope)
  const html = await page.clone().text()
  const files = [...html.matchAll(/(?:src|href)="([^"]*\/assets\/[^"]+)"/g)].map((x) => new URL(x[1], scope).href)
  const cache = await caches.open(store)
  await cache.put(scope, page)
  await cache.addAll(files)
}

async function open(request) {
  try {
    const page = await fetch(request)
    if (page.ok) await (await caches.open(store)).put(scope, page.clone())
    return page
  } catch (error) {
    const saved = await caches.match(scope)
    if (saved) return saved
    throw error
  }
}

async function asset(request) {
  const saved = await caches.match(request)
  if (saved) return saved
  const file = await fetch(request)
  if (file.ok) {
    const cache = await caches.open(store)
    await cache.put(request, file.clone())
    const old = (await cache.keys()).filter((x) => x.url.includes('/assets/'))
    await Promise.all(old.slice(0, -20).map((x) => cache.delete(x)))
  }
  return file
}

self.addEventListener('fetch', (event) => {
  const { request } = event
  if (request.method !== 'GET' || !request.url.startsWith(scope)) return
  if (request.mode === 'navigate') event.respondWith(open(request))
  else if (request.url.startsWith(scope + 'assets/')) event.respondWith(asset(request))
})

self.addEventListener('push', (event) => {
  const message = event.data?.json() ?? {}
  event.waitUntil(self.registration.showNotification(message.title ?? 'RouteCast', {
    body: message.body, tag: message.tag, lang: 'pt-BR', icon: 'icon-192.png', badge: 'badge.png', data: message.page,
  }))
})

self.addEventListener('notificationclick', (event) => {
  event.notification.close()
  const target = new URL(event.notification.data ?? '', scope).href
  event.waitUntil(self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then(async (all) => {
    const tab = all.find((x) => x.url.startsWith(scope))
    if (!tab) return self.clients.openWindow(target)
    await tab.focus()
    return tab.navigate(target).catch(() => self.clients.openWindow(target))
  }))
})
