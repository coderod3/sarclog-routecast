import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import { Ban, Star } from 'lucide-react'
import { api, option as address, displayError } from './api'
import type { Detail, Option, Plan, Report, Route } from './api'
import { useApp, useLoad } from './context'
import { digits, duration, elapsed, index, km, levelName, milliseconds, moment, notices, requested, restriction, sameDay, day, stretch, time } from './format'
import { RouteMap } from './Map'
import { advanced, gapReason, incomplete, retryDelay } from './progress'
import { SegmentStrip } from './Segments'
import { Failure, LevelMark, Loading } from './ui'

const none: Detail['itinerary'] = []

function useCompletion(report: Report, active: boolean, refresh: (signal: AbortSignal) => Promise<Report>) {
  const [state, set] = useState({ stalls: 0, turn: 0 })
  const latest = useRef({ refresh, report })
  useEffect(() => {
    latest.current = { refresh, report }
  })
  const missing = incomplete(report)
  const waiting = missing && active
  useEffect(() => {
    if (!waiting) return
    const ctrl = new AbortController()
    const { report } = latest.current
    const next = (news: boolean) => !ctrl.signal.aborted && set((s) => ({ stalls: news ? 0 : s.stalls + 1, turn: s.turn + 1 }))
    const timer = setTimeout(() => {
      latest.current.refresh(ctrl.signal).then((after) => next(advanced(report, after)), () => next(false))
    }, retryDelay(report.progress, state.stalls))
    return () => {
      clearTimeout(timer)
      ctrl.abort()
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [state.turn, waiting])
  return { missing, waiting, stalled: state.stalls > 1, retry: () => set((s) => ({ stalls: 0, turn: s.turn + 1 })) }
}

export function Analysis({
  plan, report, live, hold, refresh, panel,
}: {
  plan: Plan
  report: Report
  live: boolean
  hold: boolean
  refresh: (signal: AbortSignal) => Promise<Report>
  panel: (option: Option, route: Route, completing: boolean, other?: { name: string; open: () => void }) => ReactNode
}) {
  const { catalog } = useApp()
  const { routes } = report
  const first = useMemo(() => {
    const all = routes.flatMap((r, i) => r.options.map((o) => ({ i, o })))
    const best = all.find((x) => x.o.id === plan.approved) ?? all.find((x) => x.o.recommended)
    const route = best?.i ?? Math.max(0, routes.findIndex((r) => !r.blocked && r.options.length > 0))
    return { route, shift: best?.o.shift ?? '00:00:00' }
  }, [routes, plan.approved])
  const [chosen, choose] = useState<{ route: number; shift: string } | null>(null)
  const at = chosen ?? first
  const route = routes[at.route] ?? routes[0]
  const option = route.options.find((o) => o.shift === at.shift) ?? requested(route) ?? route.options[0]
  const [active, setActive] = useState(-1)
  const { missing, waiting, stalled, retry } = useCompletion(report, live && !hold, refresh)
  const { data: loaded, error, reload } = useLoad(
    () => (option ? api<Detail>(address(plan.id, option.id)) : Promise.reject(new Error('Sem horários viáveis para esta rota.'))),
    'option-' + option?.id,
  )
  const position = at.route + ' ' + option?.shift
  const [shown, show] = useState<{ position: string; detail: Detail }>()
  if (loaded && loaded !== shown?.detail) show({ position, detail: loaded })
  const current = loaded ?? (shown?.position === position ? shown.detail : undefined)
  const detail = current ?? (error ? undefined : shown?.detail)
  const select = useCallback((route: number, shift?: string) => {
    choose((c) => ({ route, shift: shift ?? c?.shift ?? '00:00:00' }))
    setActive(-1)
  }, [])
  const count = routes.reduce((n, r) => n + r.options.length, 0)
  const p = report.progress
  const ready = routes.findIndex((r) => r !== route && r.options.some((o) => o.approvable && o.shift === option?.shift))
  const other = ready < 0 ? undefined : { name: 'Rota ' + (ready + 1), open: () => select(ready) }

  return (
    <div className="analysis" data-testid="results" data-waiting={waiting || !loaded}>
      <div className="decision" data-testid="decision">
        {option ? (
          <>
            <Decision others={routes.some((r) => !r.blocked)} route={route} option={option} withStops={plan.draft.withStops} />
            {option.feasible && <Why
              key={position}
              detail={current}
              url={catalog.ai && live && !missing && option.feasible && option.riskIndex != null
                ? address(plan.id, option.id) + '/summary' : null}
            />}
            {panel(option, route, missing, other)}
          </>
        ) : (
          <div className="sign none"><strong>Sem horário viável</strong><p>Escolha outro prazo para esta rota.</p></div>
        )}
      </div>

      <div className="analysis-map">
        <RouteMap
          routes={routes}
          selected={routes.indexOf(route)}
          segments={detail?.itinerary ?? none}
          via={plan.draft.via ?? undefined}
          active={active}
          choose={select}
          pick={setActive}
        />
      </div>

      {count > 1 && (
        <Times
          routes={routes}
          withStops={plan.draft.withStops}
          selected={{ route: routes.indexOf(route), id: option?.id }}
          choose={select}
          waiting={missing && live}
        />
      )}

      {missing && live && p && (
        <div className="completing" role="status">
          <progress max={p.total} value={p.loaded} aria-label="Previsão recebida" />
          <span>
            {stalled ? gapReason(report) + ' Continuamos tentando e a página se atualiza sozinha.'
              : 'Completando os últimos pontos do caminho. Você já pode comparar os horários.'}{' '}
            {stalled && <button className="link" onClick={retry}>Tentar agora</button>}
          </span>
        </div>
      )}

      <div className={current || !chosen ? 'along' : 'along stale'}>
        <Failure error={option ? error : null} retry={reload} />
        {!detail && !error && option && <Loading label="Abrindo os trechos" />}
        {detail && option?.feasible && <SegmentStrip detail={detail} active={active} select={setActive} />}
        {detail && option && <Sources report={report} detail={detail} option={option} route={route} waiting={missing && live} />}
      </div>
    </div>
  )
}

function Decision({ others, route, option: o, withStops }: { others: boolean; route: Route; option: Option; withStops: boolean }) {
  const blocked = !o.feasible
  return (
    <>
      <div className={'sign l' + (blocked ? null : o.level)}>
        <div className="sign-top">
          <span>{blocked ? 'Horário já passou' : 'Risco ' + levelName(o.level).toLowerCase()}</span>
          {o.recommended && <span className="best"><Star aria-hidden="true" /> Melhor opção</span>}
        </div>
        <div className="sign-time">
          <strong>{time(o.departure)}</strong>
          <span>sair {day(o.departure)}</span>
        </div>
        <div className="sign-foot">
          <span>
            Chega às {time(o.arrival)}{!sameDay(o.arrival, o.departure) && ' de ' + day(o.arrival)}
          </span>
          <span data-testid="ir" title="Índice de risco, de 0 a 99">IR <b>{index(o)}</b></span>
        </div>
      </div>
      {route.blocked && (
        <div className="warn" data-testid="restriction">
          <strong>{route.restrictions?.length || route.notices.includes('violatedVehicleRestriction')
            ? 'A HERE indica restrição a este caminhão.' : 'Esta rota não atende ao pedido.'}</strong>
          <ul>{[...new Set(route.restrictions?.map((r) => restriction(r, route.meters)))].slice(0, 4).map((x) => <li key={x}>{x}</li>)}</ul>
          <p>O risco climático vale, mas a viagem não pode ser programada por aqui. {others ? 'Escolha outra rota.' : 'Troque o veículo ou ajuste a origem, o destino ou as paradas.'}</p>
        </div>
      )}
      {!route.blocked && !o.feasible && (
        <p className="warn">
          Para cumprir este prazo com as paradas, o caminhão já teria saído. A chegada mais cedo possível é por volta de{' '}
          <strong>{moment(Date.now() + elapsed(o.departure, o.arrival))}</strong>. Edite a viagem e escolha um prazo depois disso.
        </p>
      )}
      <dl className="facts">
        <div><dt>Distância</dt><dd>{km(route.meters)}</dd></div>
        <div><dt>Ao volante</dt><dd>{duration(milliseconds(route.driving))}</dd></div>
        <div><dt>{withStops ? 'Com paradas' : 'Total'}</dt><dd>{duration(elapsed(o.departure, o.arrival))}</dd></div>
      </dl>
      {route.continuousWarning && (
        <p className="warn">São mais de 5 h 30 ao volante e as paradas não entraram na conta. A chegada real será mais tarde.</p>
      )}
    </>
  )
}

function Why({ detail, url }: { detail?: Detail; url: string | null }) {
  const [text, set] = useState('')
  useEffect(() => {
    if (!url) return
    const ctrl = new AbortController()
    const timer = setTimeout(() => {
      api<{ text: string | null }>(url, {}, 'POST', ctrl.signal)
        .then((r) => set(r.text ?? ''))
        .catch(() => {})
    }, 500)
    return () => {
      clearTimeout(timer)
      ctrl.abort()
    }
  }, [url])
  if (!detail?.itinerary.length) return null
  const known = detail.itinerary.filter((s) => s.level != null)
  const top = Math.max(...known.map((s) => s.level!))
  const worst = known.filter((s) => s.level === top)
  const [a] = worst
  return (
    <div className="why" data-testid="summary">
      {text ? (
        <><p>{text}</p><small>Texto gerado por IA a partir desta análise.</small></>
      ) : a ? (
        <p>
          {top === 0
            ? 'Nenhum trecho pede atenção no horário de passagem.'
            : (worst.length === known.length ? 'O caminho todo tem' : worst.length === 1 ? 'Um trecho tem' : worst.length + ' de ' + known.length + ' trechos têm') +
              ' risco ' + levelName(top).toLowerCase() + (worst.length === known.length ? '.'
                : worst.length === 1 ? ', às ' + time(a.start) + '.' : ', a partir das ' + time(a.start) + '.')}
        </p>
      ) : (
        <p>Ainda não há previsão para este horário.</p>
      )}
    </div>
  )
}

const known = (o: Option) => o.exposure.reduce((sum, x) => sum + x, 0)
const total = (o: Option) => Math.max(known(o), o.drivingTicks ?? 0)
const shares = (o: Option) => [...o.exposure, total(o) - known(o)]
  .map((x, level) => [levelName(level).toLowerCase(), x / total(o)] as const)
  .filter(([, part]) => part > 1e-6)
  .map(([name, part]) => name + ' em ' + (part < .01 ? 'menos de 1' : digits(100 * part, 0)) + '%')
  .join(', ')

function Exposure({ option }: { option: Option }) {
  return (
    <span className="exposure" aria-hidden="true">
      {option.exposure.map((x, level) => x > 0 && <i key={level} className={'l' + level} style={{ flexGrow: x / total(option) }} />)}
    </span>
  )
}

function Times({
  routes, withStops, selected, choose, waiting,
}: {
  routes: Route[]
  withStops: boolean
  selected: { route: number; id?: string }
  choose: (route: number, shift?: string) => void
  waiting: boolean
}) {
  const shifts = [...new Set(routes.flatMap((r) => r.options.map((o) => o.shift)))].sort(
    (a, b) => milliseconds(a) - milliseconds(b),
  )
  const sample = (shift: string) => routes.flatMap((r) => r.options).find((o) => o.shift === shift)!
  const current = routes[selected.route]?.options.find((o) => o.id === selected.id)
  const label = (shift: string) => (withStops ? sample(shift).arrival : sample(shift).departure)
  return (
    <section className="times">
      <header>
        <h2>Compare horários e rotas</h2>
        <p>{withStops ? 'Horários de chegada' : 'Horários de saída'}</p>
      </header>
      <p className="times-help">
        Cada quadro é uma viagem inteira. O número é o índice de risco, de 0 a 99, e o símbolo mostra o pior trecho.
        A barra mostra quanto do tempo ao volante passa em cada nível.
      </p>
      <div className="times-scroll">
        <table>
          <thead>
            <tr>
              <th scope="col"><span className="hidden">Rota</span></th>
              {shifts.map((s, i) => (
                <th scope="col" key={s} className={s === '00:00:00' ? 'asked' : ''}>
                  {(i === 0 || !sameDay(label(s), label(shifts[i - 1]))) && <small>{day(label(s))}</small>}
                  <span>{time(label(s))}</span>
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {routes.map((r, i) => (
              <tr key={i} aria-current={i === selected.route || undefined}>
                <th scope="row">
                  <button type="button" className="route-pick" aria-pressed={i === selected.route} onClick={() => choose(i)}>
                    <strong>Rota {i + 1}</strong>
                    <small>{km(r.meters)}, {duration(milliseconds(r.driving))}</small>
                    {r.blocked && <small className="limited"><Ban aria-hidden="true" /> Com restrição</small>}
                  </button>
                </th>
                {shifts.map((s) => {
                  const o = r.options.find((x) => x.shift === s)
                  const off = !o || !o.feasible
                  const wait = !off && waiting && o.riskIndex == null
                  return (
                    <td key={s}>
                      {o ? (
                        <button
                          type="button"
                          className={'cell' + (off ? ' off' : '') + (wait ? ' wait' : '')}
                          aria-pressed={o.id === selected.id}
                          aria-label={'Rota ' + (i + 1) + ', saída ' + moment(o.departure) + ', ' +
                            (off ? 'horário já passou' : wait ? 'consultando a previsão' : 'risco ' + levelName(o.level) + ', índice ' + index(o) + ', ' + shares(o)) +
                            (o.recommended ? ', melhor opção' : '')}
                          onClick={() => choose(i, s)}
                        >
                          {off ? '–' : !wait && (
                            <>
                              <span className="cell-index"><LevelMark level={o.level} size={15} /> {index(o)}</span>
                              <Exposure option={o} />
                            </>
                          )}
                          {o.recommended && <Star aria-hidden="true" />}
                        </button>
                      ) : <span className="cell off">–</span>}
                    </td>
                  )
                })}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {current?.feasible && current.riskIndex != null && (
        <p className="times-now" data-testid="exposure">
          <strong>Rota {selected.route + 1}, saída {time(current.departure)}:</strong> {shares(current)} do tempo ao volante.
          {current.level === 3 && ' Um só trecho crítico já deixa a viagem inteira na faixa crítica, de 75 a 99.'}
        </p>
      )}
      <ul className="key">
        {[0, 1, 2, 3].map((n) => <li key={n}><LevelMark level={n} /> {levelName(n)}</li>)}
        {routes.some((r) => r.options.some((o) => !o.feasible)) && <li><b>–</b> Horário já passou</li>}
        <li><Star aria-hidden="true" /> Melhor opção</li>
      </ul>
    </section>
  )
}

function Sources({ report, detail, option: o, route, waiting }: { report: Report; detail: Detail; option: Option; route: Route; waiting: boolean }) {
  const { notify } = useApp()
  const samples = detail.itinerary.flatMap((s) => s.weather)
  const read = samples.flatMap((w) => (w.observation.forecast.hour ? [w.observation.forecast.hour.retrievedUtc] : [])).sort()
  const stale = samples.some((w) => w.observation.forecast.status === 1)
  const warnings = new Map(samples.flatMap((w) => {
    const n = w.observation.forecast.notice
    return n ? [[n.id ?? n.from + n.color, n] as const] : []
  }))
  const pct = (n?: number) => (n == null ? '—' : digits(Math.floor(n * 10) / 10) + '%')
  const minutes = (ticks = 0) => digits(ticks / 600000000, 0) + ' min'
  return (
    <section className="sources" data-testid="coverage">
      <h2>De onde vêm os dados</h2>
      <div className="source-grid">
        <div>
          <h3>Clima <b>{pct(o.weatherPercent)}</b></h3>
          <p>
            {detail.sources?.length ? detail.sources.join(' e ') : 'Sem resposta dos provedores'}
            {read.length > 0 && ', consultado em ' + moment(read[0])}.{stale && ' Inclui a última previsão disponível, já vencida.'}
          </p>
          {o.freshTicks && (
            <details>
              <summary>Cobertura por variável</summary>
              <p>
                De {minutes(o.drivingTicks)} ao volante: {Object.entries({ rain: 'chuva', wind: 'vento', gust: 'rajada', visibility: 'visibilidade', temperature: 'temperatura' })
                  .map(([k, name]) => name + ' ' + minutes(o.freshTicks?.[k])).join(', ')}.
              </p>
            </details>
          )}
        </div>
        <div>
          <h3>Pista <b>{pct(o.roadPercent)}</b></h3>
          <p>Rota da HERE. Pavimento da HERE ou do OpenStreetMap, pelo Valhalla.</p>
          {o.roadPercent != null && o.roadPercent < 100 && <p>Sem essa informação em {stretch(route.meters * (1 - o.roadPercent / 100))} do caminho.</p>}
        </div>
        <div>
          <h3>Avisos oficiais <b>{o.alertsPercent === 100 ? 'lista completa' : 'lista parcial'}</b></h3>
          {warnings.size ? (
            [...warnings].map(([id, n]) => <p key={id}>INMET {notices[n.color]}, de {moment(n.from)} a {moment(n.until)}.</p>)
          ) : (
            <p>{o.alertsPercent === 100 ? 'Nenhum aviso do INMET na passagem.' : 'Nenhum aviso na passagem, entre os que o INMET entregou.'}</p>
          )}
        </div>
      </div>
      {[...new Set(route.notices)].filter((n) => n !== 'violatedVehicleRestriction').map((n) => (
        <p key={n}>
          {n === 'MissingStopoverSection' ? 'A HERE não confirmou todas as paradas pedidas.' : 'Aviso da HERE: ' + n}
        </p>
      ))}
      {o.issue && !waiting && <p>{o.issue}</p>}
      <p data-testid="advisory">{report.advisory}</p>
      {detail.summary && (
        <button
          className="text"
          onClick={() =>
            navigator.clipboard.writeText([detail.summary, report.advisory].join('\n'))
              .then(() => notify('Resumo copiado'), (e) => notify(displayError(e)))
          }
        >
          Copiar resumo do cálculo
        </button>
      )}
    </section>
  )
}
