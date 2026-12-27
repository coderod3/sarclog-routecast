import { useEffect } from 'react'
import { api, displayError } from './api'
import { useApp, useLoad } from './context'
import { city, message, moment } from './format'
import { Empty, Failure, LevelMark, Loading, PageHead } from './ui'

type Item = { id: string; planId: string | null; opportunityId: string | null; message: string; due: string; readAt: string | null; segment: number | null; from: string; to: string }

export function Inbox({ trip }: { trip: string }) {
  const { refreshUnread, notify } = useApp()
  const { data, error, reload } = useLoad(() => api<Item[]>('inbox'), 'inbox')
  useEffect(refreshUnread, [data, refreshUnread])
  const read = (x: Item) =>
    x.readAt ? Promise.resolve() : api('inbox/' + x.id + '/read', {}).then(reload, (e) => notify(displayError(e)))
  const pending = data?.filter((x) => !x.readAt) ?? []
  return (
    <>
      <PageHead title="Avisos">
        {pending.length > 1 && <button onClick={() => Promise.all(pending.map((x) => api('inbox/' + x.id + '/read', {}))).then(reload, (e) => notify(displayError(e)))}>Marcar tudo como lido</button>}
      </PageHead>
      <Failure error={error} retry={reload} />
      {!data ? !error && <Loading /> : !data.length ? (
        <Empty title="Nenhum aviso"><p>Mudanças de risco nas viagens e novidades das conexões aparecem aqui.</p></Empty>
      ) : (
        <ul className="inbox">
          {data.map((x) => {
            const calm = ['Recovered', 'Completed', 'NewOpportunities', 'InterestReceived', 'ConnectionAccepted'].includes(x.message)
            return (
              <li key={x.id} data-unread={!x.readAt}>
                <a href={x.opportunityId ? '#/conexoes/' + x.opportunityId : '#/' + trip + '/' + x.planId} onClick={() => void read(x)}>
                  <LevelMark level={calm ? 0 : /crítico/i.test(x.message) ? 3 : 2} size={24} />
                  <span><strong>{message(x.message)}</strong><small>{city(x.from)} → {city(x.to)}{x.segment != null && ', trecho ' + (x.segment + 1)}, {moment(x.due)}</small></span>
                </a>
                {!x.readAt && <button className="text" onClick={() => void read(x)}>Marcar como lido</button>}
              </li>
            )
          })}
        </ul>
      )}
    </>
  )
}
