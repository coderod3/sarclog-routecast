import { useState } from 'react'
import { api, displayError } from './api'
import type { Plan } from './api'
import { useApp, useLoad } from './context'
import { city, digits, message, overdue, relativeDay, sameDay, time } from './format'
import { Empty, Failure, Level, Loading, PageHead, Segmented, Status } from './ui'

const groups = { next: [2, 3, 4], open: [0, 1], done: [5, 6] }
type Group = keyof typeof groups

export function Trips() {
  const { catalog: c, notify } = useApp()
  const [group, choose] = useState<Group>('next')
  const [text, search] = useState('')
  const [more, add] = useState<{ group: Group; rows: Plan[]; page: number } | null>(null)
  const url = (page: number) => 'product/recent?page=' + page + groups[group].map((s) => '&status=' + s).join('')
  const { data, error, reload } = useLoad(() => api<Plan[]>(url(1)), 'trips-' + group)
  const extra = more?.group === group ? more : null
  const all = [...(data ?? []), ...(extra?.rows ?? [])]
  const full = all.length > 0 && all.length % 50 === 0
  const when = (p: Plan) => p.departure ?? p.target
  const names = (p: Plan) => ({
    vehicle: c.vehicles.find((v) => v.id === p.draft.vehicleId),
    driver: c.drivers.find((x) => x.id === p.draft.driverId)?.name,
    cargo: c.cargo.find((x) => x.id === p.draft.cargoId)?.name,
  })
  const q = text.trim().toLowerCase()
  const rows = all
    .filter((p) => {
      const n = names(p)
      return !q || [p.draft.origin?.label, p.draft.destination?.label, n.vehicle?.plate, n.driver, n.cargo].join(' ').toLowerCase().includes(q)
    })
    .sort((a, b) => (Date.parse(when(a)) - Date.parse(when(b))) * (group === 'next' ? 1 : -1))
  return (
    <>
      <PageHead title="Viagens" />
      <div className="filters">
        <Segmented
          label="Situação"
          value={group}
          options={[['next', 'Programadas'], ['open', 'Em análise'], ['done', 'Encerradas']]}
          change={choose}
        />
        <input type="search" aria-label="Buscar viagem" placeholder="Cidade, placa, motorista ou carga" value={text} onChange={(e) => search(e.target.value)} />
      </div>
      <Failure error={error} retry={reload} />
      {!data ? !error && <Loading /> : !rows.length ? (
        <Empty title={q ? 'Nada encontrado' : 'Nenhuma viagem aqui'}>
          <p>{q ? 'Tente outra cidade, placa ou motorista.' : group === 'next' ? 'As viagens que você programar aparecem nesta lista.' : 'Comece por uma nova viagem.'}</p>
        </Empty>
      ) : (
        <ul className="trips">
          {rows.map((p, i) => {
            const n = names(p)
            return [
              (i === 0 || !sameDay(when(p), when(rows[i - 1]))) && <li key={'d' + p.id} className="trips-day">{relativeDay(when(p))}</li>,
              <li key={p.id} className={p.status === 3 ? 'attention' : ''}>
                <a href={'#/viagem/' + p.id}>
                  <time>{time(when(p))}<small>{p.departure ? 'saída' : p.draft.withStops ? 'chegar até' : 'sair às'}</small></time>
                  <span className="path">
                    <strong>{city(p.draft.origin?.label)} → {city(p.draft.destination?.label)}</strong>
                    <small>{overdue(p) ? 'Início não confirmado pelo motorista' : p.status === 3 ? message(p.alertReason) : [n.cargo, digits(p.draft.loadKg) + ' kg'].filter(Boolean).join(', ')}</small>
                  </span>
                  <span className="who">{n.vehicle?.plate ?? 'Veículo inativo'}<small>{n.driver ?? 'Motorista inativo'}</small></span>
                  <Status value={p.status} />
                  {p.level != null ? <Level level={p.level} /> : <span />}
                </a>
              </li>,
            ]
          })}
        </ul>
      )}
      {full && (
        <button
          onClick={async () => {
            const page = (extra?.page ?? 1) + 1
            try {
              add({ group, page, rows: [...(extra?.rows ?? []), ...(await api<Plan[]>(url(page)))] })
            } catch (e) {
              notify(displayError(e))
            }
          }}
        >
          Mostrar mais
        </button>
      )}
    </>
  )
}
