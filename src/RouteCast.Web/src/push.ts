import { api } from './api'

export type Devices = { key: string | null; devices: { id: string; label: string; created: string; endpoint: string }[] }

const agent = navigator.userAgent
const apple = /iPhone|iPad|iPod/.test(agent) || (agent.includes('Macintosh') && navigator.maxTouchPoints > 1)
const installed = matchMedia('(display-mode: standalone)').matches
export const needsInstall = apple && !installed
export const supported = 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window

const label = () => {
  const system = /iPhone/.test(agent) ? 'iPhone' : apple ? 'iPad' : /Android/.test(agent) ? 'Android'
    : /Windows/.test(agent) ? 'Windows' : /Mac/.test(agent) ? 'Mac' : /Linux/.test(agent) ? 'Linux' : 'Aparelho'
  const browser = /Edg\//.test(agent) ? 'Edge' : /Firefox\//.test(agent) ? 'Firefox' : /SamsungBrowser/.test(agent) ? 'Samsung Internet'
    : /Chrome\//.test(agent) ? 'Chrome' : /Safari\//.test(agent) ? 'Safari' : ''
  return [system, browser].filter(Boolean).join(', ')
}
const registration = () => (supported ? navigator.serviceWorker.getRegistration(import.meta.env.BASE_URL) : Promise.resolve(undefined))
export const current = async () => (await (await registration())?.pushManager.getSubscription()) ?? null

export async function enable(key: string) {
  if ((await Notification.requestPermission()) !== 'granted')
    throw new Error('O navegador bloqueou as notificações. Libere nas configurações do site e tente de novo.')
  const worker = await registration()
  if (!worker) throw new Error('Recarregue a página e tente de novo.')
  await (await current())?.unsubscribe()
  const bytes = Uint8Array.from(atob(key.replace(/-/g, '+').replace(/_/g, '/')), (c) => c.charCodeAt(0))
  let subscription: PushSubscription
  try {
    subscription = await worker.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: bytes })
  } catch (cause) {
    throw new Error('Este navegador não conseguiu ativar as notificações.', { cause })
  }
  const { endpoint, keys } = subscription.toJSON()
  await api('push', { endpoint, publicKey: keys!.p256dh, secret: keys!.auth, label: label() })
}

export async function disable() {
  const subscription = await current()
  if (!subscription) return
  await api('push/remove', { endpoint: subscription.endpoint })
  await subscription.unsubscribe()
}
