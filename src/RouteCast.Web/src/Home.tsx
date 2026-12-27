import { ArrowRight } from 'lucide-react'
import { api } from './api'
import type { Plan } from './api'
import { useBoard } from './board'
import { MatchList } from './Connections'
import { useApp, useLoad } from './context'
import { city, day, levelName, message, moment, overdue, plans, sameDay, states, time } from './format'
import { Empty, Failure, LevelMark, Loading, PageHead } from './ui'

export function Home() {
  const { session, catalog: c } = useApp()
  const { data, error, reload } = useLoad(
    () => Promise.all([
      api<Plan[]>('product/recent?status=2&status=3&status=4'),
      api<Plan[]>('product/recent?status=0&status=1'),
    ]), 'home')
  const connections = useBoard().data?.opportunities.filter((x) => x.status === 0 || x.status === 1 && !x.interested) ?? []
  if (!data) return error ? <Failure error={error} retry={reload} /> : <Loading />
  const active = [...data[0]].sort((a, b) => Date.parse(a.departure!) - Date.parse(b.departure!))
  const alerts = active.filter((p) => p.status === 3)
  const open = data[1].slice(0, 5)
  const limit = plans[c.plan]
  const hour = Number(time(Date.now()).slice(0, 2))
  const hello = hour < 5 || hour >= 18 ? 'Boa noite' : hour < 12 ? 'Bom dia' : 'Boa tarde'
  return (
    <>
      <PageHead
        title={hello + ', ' + session.name.split(' ')[0]}
        sub={alerts.length ? (alerts.length === 1 ? 'Uma viagem pede' : alerts.length + ' viagens pedem') + ' sua atenção.'
          : active.length ? 'Nenhuma viagem em alerta.' : 'Nenhuma viagem programada.'}
      />
      {alerts.map((p) => (
        <a className="sign l1 alert-sign" key={p.id} href={'#/viagem/' + p.id}>
          <LevelMark level={p.level} size={34} />
          <div>
            <strong>{city(p.draft.origin?.label)} → {city(p.draft.destination?.label)}, {moment(p.departure!)}</strong>
            <span>{message(p.alertReason)}</span>
          </div>
          <ArrowRight aria-hidden="true" />
        </a>
      ))}
      <section className="board">
        <header>
          <h2>Próximas partidas</h2>
          <a href="#/viagens">Ver todas</a>
        </header>
        {active.length ? (
          <ol>
            {active.slice(0, 8).map((p, i) => (
              <li key={p.id}>
                <a href={'#/viagem/' + p.id}>
                  <time>
                    <small>{(i === 0 || !sameDay(p.departure!, active[i - 1].departure!)) && day(p.departure!)}</small>
                    {time(p.departure!)}
                  </time>
                  <span className="to">
                    <strong>{city(p.draft.destination?.label)}</strong>
                    <small>de {city(p.draft.origin?.label)}</small>
                  </span>
                  <span className="who">
                    {c.vehicles.find((v) => v.id === p.draft.vehicleId)?.plate}
                    <small>{c.drivers.find((x) => x.id === p.draft.driverId)?.name}</small>
                  </span>
                  <span className="state">{overdue(p) ? 'Início não confirmado' : states[p.status]}</span>
                  <span className="risk"><LevelMark level={p.level} size={22} /> {levelName(p.level)}</span>
                </a>
              </li>
            ))}
          </ol>
        ) : (
          <p className="board-empty">Nenhuma partida programada. Analise uma viagem e escolha o melhor horário.</p>
        )}
      </section>
      {connections.length > 0 && (
        <section className="home-connections">
          <header><h2>Novas oportunidades</h2><a href="#/conexoes">Ver todas</a></header>
          <MatchList items={connections.slice(0, 3)} />
        </section>
      )}
      <div className="home-foot">
        <section>
          <h2>Falta decidir</h2>
          {open.length ? (
            <ul className="lines">
              {open.map((p) => (
                <li key={p.id}>
                  <a href={'#/viagem/' + p.id}>
                    <span>{city(p.draft.origin?.label)} → {city(p.draft.destination?.label)}</span>
                    <small>{states[p.status]}, {moment(p.target)}</small>
                    <ArrowRight aria-hidden="true" />
                  </a>
                </li>
              ))}
            </ul>
          ) : (
            <Empty title="Tudo decidido"><p>Rascunhos e análises sem programação aparecem aqui.</p></Empty>
          )}
        </section>
        <section>
          <h2>Rotas do mês</h2>
          <p className="big"><strong>{c.used}</strong> de {limit?.routes ?? '—'}</p>
          <progress max={limit?.routes ?? 1} value={c.used} aria-label="Rotas usadas no mês" />
          <p>Plano {limit?.name ?? c.plan}. Refazer uma análise não gasta outra rota.</p>
        </section>
      </div>
    </>
  )
}
