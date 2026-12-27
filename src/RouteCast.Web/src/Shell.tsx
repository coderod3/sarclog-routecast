import { useState } from 'react'
import type { ReactNode } from 'react'
import { Bell, Boxes, Building2, ChartNoAxesColumn, Handshake, House, LogOut, Menu, Plus, Route, Truck, Users, X } from 'lucide-react'
import { useApp } from './context'
import { Logo } from './ui'

const work = [['', 'Painel', House], ['viagens', 'Viagens', Route], ['conexoes', 'Conexões', Handshake], ['avisos', 'Avisos', Bell], ['relatorios', 'Relatórios', ChartNoAxesColumn]] as const
const registry = [['veiculos', 'Veículos', Truck], ['cargas', 'Cargas', Boxes], ['equipe', 'Equipe', Users], ['empresa', 'Empresa e plano', Building2]] as const
const driver = [['', 'Meus roteiros', Route], ['avisos', 'Avisos', Bell]] as const
type Item = (typeof work | typeof registry | typeof driver)[number]

export function Shell({ route, children }: { route: string; children: ReactNode }) {
  const { session, unread, logout } = useApp()
  const [open, toggle] = useState(false)
  const boss = session.role === 'Manager'
  const here = { viagem: 'viagens', roteiro: '' }[route] ?? route
  const list = (items: readonly Item[]) => (
    <ul>
      {items.map(([key, name, Icon]) => (
        <li key={key}>
          <a href={'#/' + key} aria-current={here === key ? 'page' : undefined} onClick={() => toggle(false)}>
            <Icon aria-hidden="true" />
            {name}
            {key === 'avisos' && unread > 0 && <b aria-label={unread + ' não lidos'}>{unread}</b>}
          </a>
        </li>
      ))}
    </ul>
  )
  return (
    <div className={'app ' + (boss ? 'boss' : 'driver')}>
      <aside data-open={open} onKeyDown={(e) => e.key === 'Escape' && toggle(false)}>
        <div className="side-head">
          <a className="wordmark" href="#/" onClick={() => toggle(false)}><Logo /> RouteCast</a>
          <button className="icon menu" aria-label="Menu" aria-expanded={open} aria-controls="nav" onClick={() => toggle(!open)}>
            {open ? <X /> : <Menu />}
          </button>
        </div>
        <nav id="nav" aria-label="Principal">
          {boss && <a className="button primary new" href="#/planejar" onClick={() => toggle(false)}><Plus aria-hidden="true" /> Nova viagem</a>}
          {boss ? <><h2>Operação</h2>{list(work)}<h2>Cadastros</h2>{list(registry)}</> : list(driver)}
          <div className="me">
            <span><strong>{session.name}</strong><small>{boss ? 'Gestor' : 'Motorista'}</small></span>
            <button className="icon" aria-label="Sair" title="Sair" onClick={logout}><LogOut /></button>
          </div>
        </nav>
      </aside>
      <main className={'page-' + (route || 'inicio')}>{children}</main>
    </div>
  )
}
