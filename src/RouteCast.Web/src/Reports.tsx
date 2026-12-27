import { useState } from 'react'
import { Download, Printer } from 'lucide-react'
import { api, displayError, download } from './api'
import type { Draft, Match } from './api'
import { useApp, useLoad } from './context'
import { categories, city, detour, digits, duration, inputTime, milliseconds, moment, rawTime } from './format'
import { Empty, Failure, Field, Level, Loading, PageHead } from './ui'

type Done = {
  id: string; level: number | null; riskIndex: number | null; departure: string; arrival: string; started: string; finished: string
  expected: string; actual: string; draft: Draft; events: { action: string }[]
}
const alerts = ['WorseBand', 'IndexIncrease', 'NewWarning']

export function Reports() {
  const { catalog: c, session, notify } = useApp()
  const [from, setFrom] = useState(() => inputTime(Date.now() - 30 * 86400000).slice(0, 10))
  const [until, setUntil] = useState(() => inputTime(Date.now()).slice(0, 10))
  const [page, setPage] = useState(1)
  const valid = !!from && !!until && from <= until
  const end = valid ? new Date(Date.parse(rawTime(until + 'T00:00')) + 86400000).toISOString() : ''
  const query = valid ? 'from=' + encodeURIComponent(rawTime(from + 'T00:00')) + '&until=' + encodeURIComponent(end) : ''
  const { data, error, reload } = useLoad(
    () => (valid ? api<Done[]>('history?' + query + '&page=' + page) : Promise.resolve([])), 'history-' + query + page)
  const connections = useLoad(() => (valid ? api<Match[]>('connections/history?' + query) : Promise.resolve([])), 'connections-' + query).data ?? []
  const delay = (x: Done) => (Date.parse(x.finished) - Date.parse(x.arrival)) / 60000
  const late = data?.filter((x) => delay(x) > 15).length ?? 0
  return (
    <>
      <PageHead title="Relatórios" sub={<span className="print-only">{session.company}, {from} a {until}</span>}>
        <button disabled={!data?.length && !connections.length} onClick={() => window.print()}><Printer /> Imprimir ou PDF</button>
        <button
          disabled={!data?.length}
          onClick={() => download('history?csv=true&' + query, 'routecast-' + from + '-' + until + '.csv').catch((e) => notify(displayError(e)))}
        >
          <Download /> CSV
        </button>
      </PageHead>
      <div className="filters">
        <Field label="De"><input type="date" value={from} max={until} onChange={(e) => { setFrom(e.target.value); setPage(1) }} /></Field>
        <Field label="Até"><input type="date" value={until} min={from} onChange={(e) => { setUntil(e.target.value); setPage(1) }} /></Field>
      </div>
      <Failure error={error} retry={reload} />
      {!data ? !error && <Loading /> : !data.length ? (
        <Empty title="Nenhuma viagem concluída no período"><p>Amplie as datas para ver outras viagens.</p></Empty>
      ) : (
        <>
          <dl className="facts wide">
            <div><dt>Viagens {data.length === 25 || page > 1 ? 'nesta página' : 'concluídas'}</dt><dd>{data.length}</dd></div>
            <div><dt>Chegaram no previsto</dt><dd>{data.length - late}</dd></div>
            <div><dt>Mais de 15 min depois</dt><dd>{late}</dd></div>
            <div><dt>Tiveram alerta</dt><dd>{data.filter((x) => x.events.some((e) => alerts.includes(e.action))).length}</dd></div>
          </dl>
          <div className="scroll">
            <table className="data">
              <thead><tr>{['Viagem', 'Veículo e motorista', 'Saída', 'Chegada', 'Duração', 'Risco aprovado', 'Alertas'].map((x) => <th key={x}>{x}</th>)}</tr></thead>
              <tbody>
                {data.map((x) => (
                  <tr key={x.id}>
                    <td><a href={'#/viagem/' + x.id}>{city(x.draft.origin?.label)} → {city(x.draft.destination?.label)}</a></td>
                    <td>{c.vehicles.find((v) => v.id === x.draft.vehicleId)?.plate ?? '—'}<small>{c.drivers.find((v) => v.id === x.draft.driverId)?.name}</small></td>
                    <td>{moment(x.started)}<small>previsto {moment(x.departure)}</small></td>
                    <td>{moment(x.finished)}<small>previsto {moment(x.arrival)}</small></td>
                    <td>{duration(milliseconds(x.actual))}<small>previsto {duration(milliseconds(x.expected))}</small></td>
                    <td><Level level={x.level} /><small>{x.riskIndex != null && 'índice ' + digits(x.riskIndex, 0)}</small></td>
                    <td>{x.events.filter((e) => alerts.includes(e.action)).length || 'Nenhum'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <div className="pager">
            {page > 1 && <button onClick={() => setPage(page - 1)}>Mais recentes</button>}
            {data.length === 25 && <button onClick={() => setPage(page + 1)}>Mais antigas</button>}
          </div>
        </>
      )}
      {connections.length > 0 && (
        <section className="report-connections">
          <header>
            <h2>Conexões fechadas no período</h2>
            <button onClick={() => download('connections/history?csv=true&' + query, 'conexoes-' + from + '-' + until + '.csv').catch((e) => notify(displayError(e)))}>
              <Download /> CSV das conexões
            </button>
          </header>
          <div className="scroll">
            <table className="data">
              <thead><tr>{['Trajeto', 'Empresa', 'Papel', 'Coleta', 'Carga', 'Desvio', 'Risco'].map((x) => <th key={x}>{x}</th>)}</tr></thead>
              <tbody>
                {connections.map((x) => (
                  <tr key={x.id}>
                    <td><a href={'#/conexoes/' + x.id}>{city(x.from)} → {city(x.to)}</a></td>
                    <td>{x.company}</td>
                    <td>{x.supplier ? 'Ofereceu o espaço' : 'Pediu o transporte'}</td>
                    <td>{moment(x.pickupAt)}</td>
                    <td>{categories[x.category]}<small>{digits(x.kg)} kg</small></td>
                    <td>{detour(x.detourKm)}</td>
                    <td><Level level={x.level} /></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>
      )}
    </>
  )
}
