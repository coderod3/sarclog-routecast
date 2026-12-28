import { createContext, useContext, useEffect, useState } from 'react'
import type { Catalog } from './api'

export type Session = { token: string; role: string; name: string; company: string }
export type AppState = {
  session: Session
  catalog: Catalog
  reload: () => Promise<void>
  unread: number
  refreshUnread: () => void
  enter: (session: Session) => void
  logout: () => void
  notify: (text: string) => void
}
export const AppContext = createContext<AppState>(null!)
export const useApp = () => useContext(AppContext)

const read = () => location.hash.replace(/^#\/?/, '').split('/').filter(Boolean)
export function useRoute() {
  const [route, set] = useState(read)
  useEffect(() => {
    const change = () => {
      set(read())
      window.scrollTo(0, 0)
    }
    window.addEventListener('hashchange', change)
    return () => window.removeEventListener('hashchange', change)
  }, [])
  return route
}
export const go = (path: string) => {
  location.hash = '/' + path
}

export function useLoad<T>(load: () => Promise<T>, key: string) {
  const [state, set] = useState<{ key: string; data?: T; error?: unknown }>({ key })
  const [turn, again] = useState(0)
  useEffect(() => {
    let live = true
    load()
      .then((data) => live && set({ key, data }))
      .catch((error) => live && set((s) => ({ key, data: s.key === key ? s.data : undefined, error })))
    return () => {
      live = false
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key, turn])
  const current = state.key === key ? state : { key }
  return { data: current.data, error: current.error, reload: () => again((n) => n + 1),
    replace: (data: T) => set({ key, data }) }
}
