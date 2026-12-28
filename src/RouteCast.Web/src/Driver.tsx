import { useEffect, useState } from 'react'
import { ArrowRight, BellRing, Map as MapIcon, WifiOff } from 'lucide-react'
import { api, displayError } from './api'
import type { Detail, Segment, SegmentAlert } from './api'
import { useApp, useLoad } from './context'
import { activity, city, day, duration, elapsed, km, levelName, message, milliseconds, moment, relativeDay, roads, sameDay, time } from './format'
import { RouteMap } from './Map'
import { kept } from './offline'
import { current, supported } from './push'
import { Alert, Empty, Failure, Level, LevelMark, Loading, PageHead, Status } from './ui'

type Trip = {
  id: string; version: number; status: number; level: number | null; alertReason: string | null; departure: string; planned: string; arrival: string
  delay: string; started: string | null; finished: string | null; plate: string; category: string; from: string; to: string
}
const open = (t: Trip) => t.status !== 5
const order = (a: Trip, b: Trip) => (b.status === 4 ? 1 : 0) - (a.status === 4 ? 1 : 0) || Date.parse(a.departure) - Date.parse(b.departure)
const minutes = (delay: string) => Math.round(milliseconds(delay) / 60000)
const when = (v: string, base: string) => (sameDay(v, base) ? time(v) : moment(v))

function Offline({ saved }: { saved: number | null }) {
  return saved && <p className="offline" role="status"><WifiOff /> Sem internet. Mostrando o que foi salvo em {moment(saved)}.</p>
}

function useClock() {
  const [now, set] = useState(Date.now)
  useEffect(() => {
    const timer = setInterval(() => set(Date.now()), 30000)
    return () => clearInterval(timer)
  }, [])
  return now
}

function TripSign({ trip: t }: { trip: Trip }) {
  return (
    <a className={'sign trip-sign l' + t.level} href={'#/roteiro/' + t.id}>
      <div className="sign-top"><span>{t.status === 4 ? 'Em andamento' : relativeDay(t.departure)}</span><span>Risco {levelName(t.level).toLowerCase()}</span></div>
      <div className="sign-time"><strong>{time(t.started ?? t.departure)}</strong><span>{city(t.from)} → {city(t.to)}</span></div>
      <div className="sign-foot"><span>Chegada prevista {when(t.arrival, t.departure)}</span><span>{t.category} {t.plate}</span></div>
    </a>
  )
}

export function NextAlert({ alert: a }: { alert: SegmentAlert }) {
  return (
    <a className={'next-alert l' + a.level} href={'#/avisos/' + a.id}>
      <LevelMark level={a.level} size={30} />
      <span>
        <small>Próximo trecho de atenção</small>
        <strong>{when(a.entry, new Date().toISOString())}, {a.place ?? 'trecho ' + (a.segment + 1)}</strong>
        <span>{a.condition}</span>
      </span>
      <ArrowRight aria-hidden="true" />
    </a>
  )
}

export function DriverToday() {
  const { session } = useApp()
  const now = useClock()
  const { data, error, reload } = useLoad(async () => {
    const { value, saved } = await kept<Trip[]>('trips')
    const next = value.filter(open).sort(order)
    const detail = next.length ? await kept<Detail>('trips/' + next[0].id).catch(() => null) : null
    return { next, detail: detail?.value, saved, silent: supported && !(await current().catch(() => null)) }
  }, 'driver-today')
  useEffect(() => {
    const refresh = () => document.visibilityState === 'visible' && reload()
    document.addEventListener('visibilitychange', refresh)
    window.addEventListener('online', refresh)
    return () => {
      document.removeEventListener('visibilitychange', refresh)
      window.removeEventListener('online', refresh)
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])
  const alert = data?.detail?.alerts?.find((a) => Date.parse(a.until) > now)
  return (
    <>
      <PageHead title={'Olá, ' + session.name.split(' ')[0]} sub={session.company} />
      {data && <Offline saved={data.saved} />}
      <Failure error={error} retry={reload} />
      {!data ? !error && <Loading /> : !data.next.length ? (
        <Empty title="Nenhuma viagem para você"><p>Quando o gestor enviar um roteiro, ele aparece aqui.</p></Empty>
      ) : (
        <>
          <TripSign trip={data.next[0]} />
          {alert && <NextAlert alert={alert} />}
          <a className="button primary large" href={'#/roteiro/' + data.next[0].id}>{data.next[0].status === 4 ? 'Continuar a viagem' : 'Ver roteiro'} <ArrowRight /></a>
        </>
      )}
      {data?.silent && (
        <a className="nudge" href="#/perfil"><BellRing aria-hidden="true" /><span><strong>Receba os avisos no celular</strong><small>Ative as notificações deste aparelho.</small></span><ArrowRight aria-hidden="true" /></a>
      )}
      {!!data && data.next.length > 1 && (
        <section className="stack">
          <h2>Depois</h2>
          <TripLines trips={data.next.slice(1, 4)} />
        </section>
      )}
    </>
  )
}

function TripLines({ trips }: { trips: Trip[] }) {
  return (
    <ul className="journeys">
      {trips.map((t) => (
        <li key={t.id}>
          <a href={'#/roteiro/' + t.id}>
            <LevelMark level={t.level} size={24} />
            <span>
              <strong>{city(t.from)} → {city(t.to)}</strong>
              {t.finished ? (
                <small>
                  {day(t.finished)}. Previsto {time(t.departure)} a {when(t.planned, t.departure)}, feito {time(t.started!)} a {when(t.finished, t.started!)}
                </small>
              ) : <small>{t.status === 4 ? 'Em andamento, chegada ' + moment(t.arrival) : moment(t.departure)}, {t.plate}</small>}
            </span>
            {t.finished && <Lateness ms={elapsed(t.planned, t.finished)} />}
          </a>
        </li>
      ))}
    </ul>
  )
}

function Lateness({ ms }: { ms: number }) {
  const late = Math.round(ms / 60000)
  return <em data-late={late > 15}>{Math.abs(late) < 5 ? 'no horário' : duration(Math.abs(ms)) + (late > 0 ? ' depois' : ' antes')}</em>
}

export function DriverTrips() {
  const { data, error, reload } = useLoad(() => kept<Trip[]>('trips'), 'driver-trips')
  const next = data?.value.filter(open).sort(order) ?? []
  const done = data?.value.filter((t) => !open(t)) ?? []
  return (
    <>
      <PageHead title="Viagens" />
      {data && <Offline saved={data.saved} />}
      <Failure error={error} retry={reload} />
      {!data ? !error && <Loading /> : !data.value.length ? (
        <Empty title="Nenhuma viagem ainda"><p>Os roteiros enviados pelo gestor ficam guardados aqui.</p></Empty>
      ) : (
        <>
          {!!next.length && <section className="stack"><h2>Próximas</h2><TripLines trips={next} /></section>}
          {!!done.length && <section className="stack"><h2>Concluídas</h2><TripLines trips={done} /></section>}
        </>
      )}
    </>
  )
}

type Group = Segment & { count: number }
function group(detail: Detail) {
  const list: Group[] = []
  const paused = new Set(detail.stops.map((x) => x.segment))
  for (const s of detail.itinerary) {
    const last = list.at(-1)
    if (last && last.place === s.place && last.level === s.level && last.condition === s.condition && last.road?.road?.type === s.road?.road?.type && !paused.has(last.ordinal))
      Object.assign(last, { meters: last.meters + s.meters, end: s.end, ordinal: s.ordinal, count: last.count + 1 })
    else list.push({ ...s, count: 1 })
  }
  return list
}

export function DriverTrip({ id }: { id: string }) {
  const { notify } = useApp()
  const now = useClock()
  const { data, error, reload } = useLoad(async () => {
    const list = await kept<Trip[]>('trips')
    const trip = list.value.find((t) => t.id === id)
    if (!trip) return null
    const detail = await kept<Detail>('trips/' + id, () => open(trip))
    return { trip, detail: detail.value, saved: detail.saved }
  }, 'driver-' + id)
  const [aware, accept] = useState(false)
  const [busy, wait] = useState(false)
  const [mapped, map] = useState(false)
  const [whole, show] = useState(false)
  if (data === null) return <Empty title="Este roteiro não está mais com você"><p>O gestor pode ter cancelado ou trocado o motorista.</p><a className="button" href="#/">Voltar ao início</a></Empty>
  if (!data) return error ? <Failure error={error} retry={reload} /> : <Loading label="Abrindo o roteiro" />
  const { trip, detail, saved } = data
  const op = detail.operation!
  const running = op.status === 4, finished = op.status === 5, alert = op.status === 3
  const delay = minutes(op.delay)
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
  const next = finished ? undefined : detail.alerts?.find((a) => Date.parse(a.until) > now)
  const forecast = detail.itinerary.flatMap((s) => (s.retrieved ? [Date.parse(s.retrieved)] : []))
  const list = group(detail)
  const past = (end: string) => running && Date.parse(end) < now
  const done = list.filter((s) => past(s.end) && detail.stops.every((x) => x.segment !== s.ordinal || past(x.end))).length
  const behind = Math.min(done, list.length - 1)
  return (
    <div className="driver-trip">
      <header>
        <Status value={op.status} />
        <h1>{city(trip.from)} → {city(trip.to)}</h1>
        <p>{km(total)}, {trip.category} {trip.plate}</p>
      </header>
      <Offline saved={saved} />
      <dl className="trip-times">
        <div><dt>{op.started ? 'Saiu às' : 'Saída'}</dt><dd>{time(op.departure)}</dd><small>{day(op.departure)}</small></div>
        <div><dt>{finished ? 'Chegou às' : 'Chegada prevista'}</dt><dd>{time(op.finished ?? op.arrival)}</dd><small>{day(op.finished ?? op.arrival)}</small></div>
      </dl>
      {op.started && Math.abs(delay) > 0 && !finished && (
        <p className="adjusted" data-testid="adjusted">Horários ajustados em {delay > 0 ? '+' : '−'}{duration(Math.abs(delay) * 60000)}, conforme a saída real.</p>
      )}
      {alert && <Alert><strong>Atenção antes de sair.</strong> {message(op.alertReason)} Fale com o gestor se tiver dúvida.</Alert>}
      {next && <NextAlert alert={next} />}
      <section className="stack">
        <div className="section-head">
          <h2>Roteiro</h2>
          <button className="text" onClick={() => map(!mapped)}><MapIcon /> {mapped ? 'Esconder mapa' : 'Ver no mapa'}</button>
        </div>
        {mapped && (
          <div className="driver-map">
            <RouteMap
              routes={[{ geometry: [detail.itinerary.flatMap((s) => s.points)], blocked: false, restrictions: [], meters: total }]}
              selected={0}
              segments={detail.itinerary}
            />
          </div>
        )}
        {behind > 0 && (
          <button onClick={() => show(!whole)}>{whole ? 'Esconder os trechos já percorridos' : behind === 1 ? 'Ver o trecho já percorrido' : 'Ver os ' + behind + ' trechos já percorridos'}</button>
        )}
        <ol className="itinerary">
          {list.map((s, i, all) => (whole || i >= behind) && [
            <li key={s.ordinal} className={'l' + s.level} data-past={past(s.end)}>
              <time>{time(s.start)}</time>
              <span className="rail" aria-hidden="true"><LevelMark level={s.level} /></span>
              <div>
                <strong>{s.place ?? 'Trecho ' + (s.ordinal + 1)}</strong>
                <span>{s.condition}</span>
                <small>{km(s.meters)}, {(roads[s.road?.road?.type ?? -1] ?? 'via não confirmada').toLowerCase()}</small>
                <Level level={s.level} />
                {s.advice && (s.advice !== all[i - 1]?.advice || (!whole && i === behind)) && <p className="advice">{s.advice}</p>}
              </div>
            </li>,
            ...detail.stops.filter((x) => x.segment === s.ordinal).map((x) => (
              <li key={x.start} className="pause" data-past={past(x.end)}>
                <time>{time(x.start)}</time>
                <span className="rail" aria-hidden="true"><b>P</b></span>
                <div><strong>{activity(x.activity)}</strong><small>{duration(elapsed(x.start, x.end))}, até {when(x.end, x.start)}</small></div>
              </li>
            )),
          ])}
          <li className="end"><time>{time(op.arrival)}</time><span className="rail" aria-hidden="true"><b>B</b></span><div><strong>{city(trip.to)}</strong><small>{trip.to}</small></div></li>
        </ol>
      </section>
      <p className="hint">
        {forecast.length > 0 && 'Previsão de ' + moment(Math.min(...forecast)) + '. '}Condições reais podem mudar. Sua localização não é acompanhada.
      </p>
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
