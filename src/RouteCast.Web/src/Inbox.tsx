import { useEffect } from 'react'
import { ArrowRight } from 'lucide-react'
import { api, displayError } from './api'
import { useApp, useLoad } from './context'
import { city, levelName, message, moment, time } from './format'
import { Empty, Failure, LevelMark, Loading, PageHead } from './ui'

type Item = {
  id: string; planId: string | null; opportunityId: string | null; message: string; due: string; readAt: string | null; segment: number | null
  entry: string | null; place: string | null; condition: string | null; level: number | null; retrieved: string | null; from: string | null; to: string | null
}
const calm = ['Recovered', 'Completed', 'NewOpportunities', 'InterestReceived', 'ConnectionAccepted', 'RouteShared', 'PlanEnded']
const place = (x: Item) => x.place ?? 'trecho ' + (x.segment! + 1)
const title = (x: Item) => (x.segment == null ? message(x.message) : 'Risco ' + levelName(x.level).toLowerCase() + ' às ' + time(x.entry ?? x.due) + ', ' + place(x))
const route = (x: Item) => (x.from && x.to ? city(x.from) + ' → ' + city(x.to) + ', ' : '')

function target(x: Item, trip: string) {
  if (x.segment != null) return 'avisos/' + x.id
  if (x.opportunityId) return 'conexoes/' + x.opportunityId
  if (!x.planId || /^(Usage|Payment|Plan)/.test(x.message)) return 'assinatura'
  return trip === 'roteiro' && x.message === 'TripCancelled' ? 'viagens' : trip + '/' + x.planId
}

export function Inbox({ trip, id }: { trip: string; id?: string }) {
  const { refreshUnread, notify } = useApp()
  const { data, error, reload } = useLoad(() => api<Item[]>('inbox'), 'inbox')
  useEffect(refreshUnread, [data, refreshUnread])
  const chosen = id ? data?.find((x) => x.id === id) : undefined
  const read = (x: Item) =>
    x.readAt ? Promise.resolve() : api('inbox/' + x.id + '/read', {}).then(reload, (e) => notify(displayError(e)))
  useEffect(() => {
    if (!chosen) return
    void read(chosen)
    if (chosen.segment == null) location.replace('#/' + target(chosen, trip))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [chosen?.id])
  if (id && data) return chosen?.segment != null ? <Warning item={chosen} trip={trip} />
    : chosen ? <Loading /> : <Empty title="Este aviso não está mais disponível"><a className="button" href="#/avisos">Ver avisos</a></Empty>
  const pending = data?.filter((x) => !x.readAt) ?? []
  return (
    <>
      <PageHead title="Avisos">
        {pending.length > 1 && <button onClick={() => Promise.all(pending.map((x) => api('inbox/' + x.id + '/read', {}))).then(reload, (e) => notify(displayError(e)))}>Marcar tudo como lido</button>}
      </PageHead>
      <Failure error={error} retry={reload} />
      {!data ? !error && <Loading /> : !data.length ? (
        <Empty title="Nenhum aviso"><p>{trip === 'roteiro' ? 'Roteiros novos, mudanças de horário e trechos de risco aparecem aqui.' : 'Mudanças de risco nas viagens e novidades das conexões aparecem aqui.'}</p></Empty>
      ) : (
        <ul className="inbox">
          {data.map((x) => (
            <li key={x.id} data-unread={!x.readAt}>
              <a href={'#/' + target(x, trip)} onClick={() => void read(x)}>
                <LevelMark level={x.level ?? (calm.includes(x.message) ? 0 : 2)} size={24} />
                <span><strong>{title(x)}</strong><small>{x.condition && x.condition + '. '}{route(x)}{moment(x.due)}</small></span>
              </a>
              {!x.readAt && <button className="text" onClick={() => void read(x)}>Marcar como lido</button>}
            </li>
          ))}
        </ul>
      )}
    </>
  )
}

function Warning({ item: x, trip }: { item: Item; trip: string }) {
  return (
    <div className="warning">
      <div className={'sign l' + x.level}>
        <div className="sign-top"><span>Risco {levelName(x.level).toLowerCase()}</span></div>
        <h1>{place(x).replace(/^trecho/, 'Trecho')}</h1>
        <div className="sign-foot"><span>Passagem prevista {moment(x.entry ?? x.due)}</span></div>
      </div>
      <section>
        {x.condition && <><h2>O que esperar</h2><p>{x.condition}</p></>}
        <h2>O que fazer</h2>
        <p>{x.message}</p>
        <small>{route(x)}{x.retrieved ? 'previsão de ' + moment(x.retrieved) : 'horário da previsão não informado'}. Condições reais podem mudar.</small>
      </section>
      <a className="button primary large" href={'#/' + trip + '/' + x.planId}>Ver no roteiro <ArrowRight /></a>
      <a className="button" href="#/avisos">Todos os avisos</a>
    </div>
  )
}
