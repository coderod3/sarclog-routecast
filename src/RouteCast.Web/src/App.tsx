import { useCallback, useEffect, useMemo, useState } from 'react'
import { Access } from './Access'
import { api, sign } from './api'
import type { Catalog } from './api'
import { Connections } from './Connections'
import { AppContext, useRoute } from './context'
import type { Session } from './context'
import { DriverToday, DriverTrip, DriverTrips } from './Driver'
import { Home } from './Home'
import { Inbox } from './Inbox'
import { Legal } from './Legal'
import { forget } from './offline'
import { Planner } from './Planner'
import { Profile } from './Profile'
import { disable } from './push'
import { CargoTypes, Company, Team, Vehicles } from './Registry'
import { Reports } from './Reports'
import { Shell } from './Shell'
import { Subscription } from './Subscription'
import { Trip } from './Trip'
import { Trips } from './Trips'
import { Boundary, Empty, Failure, Loading } from './ui'

const key = 'routecast.session'
function stored(): Session | null {
  try {
    const value = JSON.parse(sessionStorage.getItem(key) ?? localStorage.getItem(key) ?? 'null') as Session | null
    if (value?.token) sign(value.token)
    return value
  } catch {
    return null
  }
}
const titles: Record<string, string> = {
  planejar: 'Nova viagem', viagem: 'Viagem', viagens: 'Viagens', avisos: 'Avisos', relatorios: 'Relatórios', veiculos: 'Veículos',
  cargas: 'Cargas', conexoes: 'Conexões', equipe: 'Equipe', empresa: 'Empresa', assinatura: 'Plano e assinatura', perfil: 'Meu perfil', roteiro: 'Roteiro', termos: 'Termos de uso', privacidade: 'Política de privacidade',
}

export function App() {
  const [session, set] = useState(stored)
  const [catalog, setCatalog] = useState<Catalog | null>(null)
  const [error, fail] = useState<unknown>(null)
  const [unread, setUnread] = useState(0)
  const [notice, setNotice] = useState('')
  const [toast, setToast] = useState('')
  const [page = '', id, target] = useRoute()
  const manager = session?.role === 'Manager'
  const legal = page === 'termos' || page === 'privacidade' ? page : null

  const leave = useCallback((text = '') => {
    sign('')
    sessionStorage.removeItem(key)
    localStorage.removeItem(key)
    forget()
    set(null)
    setCatalog(null)
    setUnread(0)
    setToast('')
    setNotice(text)
  }, [])
  const enter = useCallback((next: Session) => {
    sign(next.token)
    ;(next.role === 'Driver' ? localStorage : sessionStorage).setItem(key, JSON.stringify(next))
    fail(null)
    setNotice('')
    set(next)
  }, [])
  const logout = useCallback(async () => {
    await Promise.race([disable().catch(() => {}), new Promise((done) => setTimeout(done, 3000))])
    leave()
    location.hash = ''
  }, [leave])
  useEffect(() => {
    const expire = () => leave('Sua sessão expirou. Entre para continuar de onde parou.')
    window.addEventListener('expired', expire)
    return () => window.removeEventListener('expired', expire)
  }, [leave])

  const reload = useCallback(async () => {
    try {
      setCatalog(await api<Catalog>('product/catalog'))
      fail(null)
    } catch (e) {
      fail(e)
    }
  }, [])
  const refreshUnread = useCallback(() => {
    api<{ readAt: string | null }[]>('inbox').then((x) => setUnread(x.filter((i) => !i.readAt).length), () => {})
  }, [])
  const signed = !!session
  useEffect(() => {
    if (!signed) return
    if (manager) void reload()
    refreshUnread()
    const extend = () => {
      api<{ accessToken: string } & Omit<Session, 'token'>>('session', {}).then(
        (r) => enter({ token: r.accessToken, role: r.role, name: r.name, company: r.company }), () => {})
    }
    if (!manager) extend()
    const renew = setInterval(extend, 15 * 60000)
    const inbox = setInterval(refreshUnread, 60000)
    return () => {
      clearInterval(renew)
      clearInterval(inbox)
    }
  }, [signed, manager, reload, refreshUnread, enter])
  useEffect(() => {
    if (!toast) return
    const timer = setTimeout(() => setToast(''), 5000)
    return () => clearTimeout(timer)
  }, [toast])
  useEffect(() => {
    document.title = (unread && signed ? '(' + unread + ') ' : '') + ((signed || legal) && titles[page] ? titles[page] + ' | ' : '') + 'RouteCast'
  }, [page, legal, unread, signed])

  const state = useMemo(
    () => session && { session, catalog: catalog!, reload, unread, refreshUnread, enter, logout: () => void logout(), notify: setToast },
    [session, catalog, reload, unread, refreshUnread, enter, logout],
  )
  if (legal) return <Legal key={legal} page={legal} />
  if (!state) return <Access enter={enter} notice={notice} />
  const missing = <Empty title="Página não encontrada"><a className="button" href="#/">Voltar ao início</a></Empty>
  const screens: Record<string, () => React.ReactNode> = manager
    ? {
        '': () => <Home />, planejar: () => <Planner id={id} />, viagem: () => (id ? <Trip key={id} id={id} /> : missing),
        viagens: () => <Trips />, conexoes: () => <Connections id={id} target={target} />, avisos: () => <Inbox trip="viagem" id={id} />, relatorios: () => <Reports />, veiculos: () => <Vehicles />,
        cargas: () => <CargoTypes />, equipe: () => <Team />, empresa: () => <Company />, assinatura: () => <Subscription session={id} />, perfil: () => <Profile />,
      }
    : {
        '': () => <DriverToday />, viagens: () => <DriverTrips />, roteiro: () => (id ? <DriverTrip key={id} id={id} /> : missing),
        avisos: () => <Inbox trip="roteiro" id={id} />, perfil: () => <Profile />,
      }
  return (
    <AppContext value={state}>
      <Shell route={page}>
        {manager && !catalog ? (error ? <Failure error={error} retry={reload} /> : <Loading />)
          : <Boundary key={page + '/' + (page === 'conexoes' || page === 'assinatura' ? '' : id)}>{(screens[page] ?? (() => missing))()}</Boundary>}
      </Shell>
      <div className="toast" role="status" data-on={!!toast}>{toast}</div>
    </AppContext>
  )
}
