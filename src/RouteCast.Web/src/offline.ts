import { api } from './api'

const prefix = 'routecast.offline.'

export async function kept<T>(path: string, keep: (value: T) => boolean = () => true) {
  try {
    const value = await api<T>(path)
    try {
      if (keep(value)) localStorage.setItem(prefix + path, JSON.stringify({ value, at: Date.now() }))
      else localStorage.removeItem(prefix + path)
    } catch {
      localStorage.removeItem(prefix + path)
    }
    return { value, saved: null }
  } catch (error) {
    const copy = error instanceof TypeError && localStorage.getItem(prefix + path)
    if (!copy) throw error
    const { value, at } = JSON.parse(copy) as { value: T; at: number }
    return { value, saved: at }
  }
}

export function forget() {
  for (const key of Object.keys(localStorage)) if (key.startsWith(prefix)) localStorage.removeItem(key)
}
