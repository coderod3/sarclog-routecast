import { useState } from 'react'
import { api, displayError } from './api'
import type { Detail } from './api'
import { useApp, useLoad } from './context'
import { activity, city, conditions, day, duration, elapsed, km, levelName, message, moment, relativeDay, roads, time } from './format'
import { Alert, Empty, Failure, Level, LevelMark, Loading, PageHead, Status } from './ui'

type Trip = {
  id: string; version: number; status: number; level: number | null; alertReason: string | null; departure: string; arrival: string
  started: string | null; finished: string | null; plate: string; from: string; to: string
}

export function DriverTrips() {
  const { session } = useApp()
  const { data, error, reload } = useLoad(() => api<Trip[]>('trips'), 'driver-trips')
  const next = data?.filter((t) => t.status !== 5).sort((a, b) => (b.status === 4 ? 1 : 0) - (a.status === 4 ? 1 : 0) || Date.parse(a.departure) - Date.parse(b.departure))
  const done = data?.filter((t) => t.status === 5).slice(0, 10)
  return (
    <>
      <PageHead title="Meus roteiros" sub={session.company} />
      <Failure error={error} retry={reload} />
      {!data ? !error && <Loading /> : !next!.length ? (
        <Empty title="Nenhuma viagem para você"><p>Quando o gestor enviar um roteiro, ele aparece aqui.</p></Empty>
      ) : (
        next!.map((t) => (
          <a className={'sign trip-sign l' + t.level} key={t.id} href={'#/roteiro/' + t.id}>
            <div className="sign-top"><span>{t.status === 4 ? 'Em andamento' : relativeDay(t.departure)}</span><span>Risco {levelName(t.level).toLowerCase()}</span></div>
            <div className="sign-time"><strong>{time(t.started ?? t.departure)}</strong><span>{city(t.from)} → {city(t.to)}</span></div>
            <div className="sign-foot"><span>Chegada prevista {moment(t.arrival)}</span><span>{t.plate}</span></div>
          </a>
        ))
      )}
      {!!done?.length && (
        <section>
          <h2>Concluídas</h2>
          <ul className="lines">
            {done.map((t) => (
              <li key={t.id}><a href={'#/roteiro/' + t.id}><span>{city(t.from)} → {city(t.to)}</span><small>{day(t.finished!)}</small></a></li>
            ))}
          </ul>
        </section>
      )}
    </>
  )
}

export function DriverTrip({ id }: { id: string }) {
  const { notify } = useApp()
  const { data, error, reload } = useLoad(async () => {
    const [list, detail] = await Promise.all([api<Trip[]>('trips'), api<Detail>('trips/' + id)])
    return { trip: list.find((t) => t.id === id)!, detail }
  }, 'driver-' + id)
  const [aware, accept] = useState(false)
  const [busy, wait] = useState(false)
  if (!data) return error ? <Failure error={error} retry={reload} /> : <Loading label="Abrindo o roteiro" />
  const { trip, detail } = data
  const op = detail.operation!
  const running = op.status === 4, finished = op.status === 5, alert = op.status === 3
  async function act(path: string, body: unknown, text: string) {
    wait(true)
    try {
      await api('trips/' + id + '/' + path, body)
      notify(text)
      reload()
    } catch (e) {
      notify(displayError(e))
    } finally {
      wait(false)
    }
  }
  const total = detail.itinerary.reduce((n, s) => n + s.meters, 0)
  return (
    <div className="driver-trip">
      <header>
        <Status value={op.status} />
        <h1>{city(trip.from)} → {city(trip.to)}</h1>
        <p>{running || finished ? 'Saída real' : 'Saída'} {moment(op.departure)}. Chegada prevista {moment(op.arrival)}. {km(total)}, {trip.plate}.</p>
      </header>
      {alert && <Alert><strong>Atenção antes de sair.</strong> {message(op.alertReason)} Fale com o gestor se tiver dúvida.</Alert>}
      <ol className="itinerary">
        {detail.itinerary.map((s, i) => [
          <li key={i} className={'l' + s.level}>
            <time>{time(s.start)}</time>
            <span className="rail" aria-hidden="true"><LevelMark level={s.level} /></span>
            <div>
              <strong>{conditions(s)}</strong>
              <small>{km(s.meters)}, {(roads[s.road?.road?.type ?? -1] ?? 'via não confirmada').toLowerCase()}</small>
              <Level level={s.level} />
            </div>
          </li>,
          ...detail.stops.filter((x) => x.segment === s.ordinal).map((x) => (
            <li key={x.start} className="pause">
              <time>{time(x.start)}</time>
              <span className="rail" aria-hidden="true"><b>P</b></span>
              <div><strong>{activity(x.activity)}</strong><small>{duration(elapsed(x.start, x.end))}, até {time(x.end)}</small></div>
            </li>
          )),
        ])}
        <li className="end"><time>{time(op.arrival)}</time><span className="rail" aria-hidden="true"><b>B</b></span><div><strong>{city(trip.to)}</strong><small>{trip.to}</small></div></li>
      </ol>
      <p className="hint">Previsão de apoio. Condições reais podem mudar. Sua localização não é acompanhada.</p>
      {!finished && (
        <div className="touch">
          {alert && <label><input type="checkbox" checked={aware} onChange={(e) => accept(e.target.checked)} /> Li o alerta e vou seguir</label>}
          {running ? (
            <button className="primary" disabled={busy} onClick={() => act('finish', {}, 'Viagem concluída. Bom descanso!')}>Cheguei ao destino</button>
          ) : (
            <button className="primary" disabled={busy || (alert && !aware)} onClick={() => act('start', { version: op.version, acknowledgeAlert: alert }, 'Boa viagem! Os horários foram ajustados.')}>Iniciar viagem</button>
          )}
        </div>
      )}
    </div>
  )
}
