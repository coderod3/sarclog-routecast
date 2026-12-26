import { useEffect, useRef } from 'react'
import type { CSSProperties } from 'react'
import { CloudRain, Eye, Thermometer, Wind } from 'lucide-react'
import type { Detail, Segment } from './api'
import { activity, conditions, digits, duration, elapsed, km, levelName, milliseconds, notices, peakOf, roads, time } from './format'
import { Level, LevelMark } from './ui'

const share = (value: number | null | undefined, max: number) =>
  ({ '--h': Math.min(100, ((value ?? 0) / max) * 100) + '%' }) as CSSProperties
const show = (value: number | null | undefined, precision = 0) => (value == null ? '—' : digits(value, precision))

export function SegmentStrip({ detail, active, select }: { detail: Detail; active: number; select: (i: number) => void }) {
  const box = useRef<HTMLDivElement>(null)
  const list = detail.itinerary
  useEffect(() => {
    if (active < 0) return
    const item = box.current?.querySelector<HTMLElement>('[data-segment="' + active + '"]')
    if (item && box.current)
      box.current.scrollTo({ left: item.offsetLeft - box.current.clientWidth / 2, behavior: 'smooth' })
  }, [active])
  return (
    <section className="strip">
      <header>
        <h2>O que o caminhão encontra no caminho</h2>
        <p>Pior condição de cada trecho, na hora da passagem. Toque em um trecho para ver o motivo.</p>
      </header>
      <div className="strip-body">
        <div className="strip-names" aria-hidden="true">
          <span />
          <span>Risco</span>
          <span><CloudRain /> Chuva <small>mm/h</small></span>
          <span><Wind /> Rajada <small>km/h</small></span>
          <span><Eye /> Visibilidade <small>km</small></span>
          <span><Thermometer /> Temperatura <small>°C</small></span>
        </div>
        <div className="strip-scroll" ref={box}>
          {list.map((s, i) => {
            const h = peakOf(s)?.observation.forecast.hour
            const gust = h ? Math.max(h.gustKph ?? 0, h.windKph ?? 0) : null
            const sight = h?.visibilityMeters == null ? null : h.visibilityMeters / 1000
            return [
              <button
                key={i}
                type="button"
                className="strip-item"
                data-segment={i}
                aria-pressed={active === i}
                aria-label={'Trecho ' + (i + 1) + ', ' + time(s.start) + ', risco ' + levelName(s.level) + '. ' + conditions(s)}
                style={{ flexGrow: Math.max(1, milliseconds(s.driving) / 600000) }}
                onClick={() => select(active === i ? -1 : i)}
              >
                <span className="at">{time(s.start)}</span>
                <span className={'lane l' + s.level}><LevelMark level={s.level} size={16} /></span>
                <span className="bar rain" style={share(h?.precipitationMmPerHour, 50)}><em>{show(h?.precipitationMmPerHour, 1)}</em></span>
                <span className="bar" style={share(gust, 100)}><em>{show(gust)}</em></span>
                <span className="plain">{show(sight, 1)}</span>
                <span className="plain">{show(h?.temperatureCelsius)}</span>
              </button>,
              ...detail.stops.filter((x) => x.segment === s.ordinal).map((x) => (
                <span className="strip-stop" key={x.start} title={activity(x.activity) + ', ' + time(x.start) + ' a ' + time(x.end)}>
                  <span className="at">{time(x.start)}</span>
                  <b>P</b>
                  <em>{activity(x.activity)}, {duration(elapsed(x.start, x.end))}</em>
                </span>
              )),
            ]
          })}
        </div>
      </div>
      {list[active] && <SegmentDetail segment={list[active]} number={active + 1} />}
      <details className="as-table">
        <summary>Ver todos os trechos em tabela</summary>
        <div className="scroll">
          <table>
            <thead>
              <tr>{['Trecho', 'Passagem', 'Distância', 'Via', 'Condição prevista', 'Risco'].map((x) => <th key={x}>{x}</th>)}</tr>
            </thead>
            <tbody>
              {list.map((s, i) => (
                <tr key={i}>
                  <td>{i + 1}</td>
                  <td>{time(s.start)} a {time(s.end)}</td>
                  <td>{km(s.meters)}</td>
                  <td>{roads[s.road?.road?.type ?? -1] ?? 'Não confirmada'}</td>
                  <td>{conditions(s)}</td>
                  <td><Level level={s.level} /></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </details>
    </section>
  )
}

function SegmentDetail({ segment: s, number }: { segment: Segment; number: number }) {
  const sample = peakOf(s)?.observation
  const f = sample?.factors, h = sample?.forecast.hour, notice = sample?.forecast.notice
  const factors: [string, string, number | null | undefined][] = [
    ['Chuva', show(h?.precipitationMmPerHour, 1) + ' mm/h', f?.precipitation?.level],
    ['Vento e rajada', show(h?.windKph) + ' e ' + show(h?.gustKph) + ' km/h', f?.wind?.level],
    ['Visibilidade', h?.visibilityMeters == null ? '—' : km(h.visibilityMeters), f?.visibility?.level],
    ['Temperatura', show(h?.temperatureCelsius) + ' °C', f?.temperature?.level],
  ]
  return (
    <div className="segment" data-testid="segment">
      <div>
        <h3>Trecho {number}</h3>
        <Level level={s.level} />
        <p>
          {time(s.start)} a {time(s.end)}, {km(s.meters)}, {(roads[s.road?.road?.type ?? -1] ?? 'via não confirmada').toLowerCase()}
        </p>
        {s.explanation && <p>{s.explanation}</p>}
        {notice && <p>Aviso {notices[notice.color]} do INMET na passagem.</p>}
        {!!s.missing?.length && <p>Sem informação de {s.missing.join(', ')}.</p>}
      </div>
      <dl>
        {factors.map(([name, value, level]) => (
          <div key={name}>
            <dt>{name}</dt>
            <dd>{value}</dd>
            {level != null && <Level level={level} />}
          </div>
        ))}
      </dl>
    </div>
  )
}
