import assert from 'node:assert/strict'

function ticks(text) {
  const m = /^(?:(\d+)\.)?(\d\d):(\d\d):(\d\d)(?:\.(\d{1,7}))?$/.exec(text)
  assert(m, 'Duração ausente ou fora do formato TimeSpan')
  const [, d = '0', h, min, s, f = ''] = m
  assert(+h < 24 && +min < 60 && +s < 60)
  const n = (((+d * 24 + +h) * 60 + +min) * 60 + +s) * 1e7 + Number(f.padEnd(7, '0'))
  assert(Number.isSafeInteger(n))
  return n
}

const near = (a, b, values) => Math.abs(a - b) <= 10 * values

const fields = {
  rain: 'precipitationMmPerHour', wind: 'windKph', gust: 'gustKph',
  visibility: 'visibilityMeters', temperature: 'temperatureCelsius',
}

export async function verifyCoverage(preview, getDetail, { requireLong = true, requireStops = true } = {}) {
  const p = preview.progress
  const issues = []
  const rows = []
  const check = (ok, id, reason) => {
    if (!ok) issues.push(id + ' ' + reason)
  }
  check(p?.total > 0 && p.loaded === p.total && p.pending === 0, 'prévia', 'carga incompleta')
  check(!preview.diagnostics?.sampleLimit, 'prévia', 'limite de amostras')
  const visited = new Set()
  let long = 0
  for (const r of preview.routes) {
    if (r.blocked || r.beyondSevenDays) continue
    const options = r.options.filter(o => o.feasible)
    check(options.length > 0, 'R' + r.route, 'sem horário viável para o ensaio')
    for (const o of options) {
      const id = 'R' + r.route + '/H' + o.index
      check(!visited.has(id), id, 'opção duplicada')
      visited.add(id)
      const detail = await getDetail(r.route, o.index)
      const total = ticks(r.driving)
      check(total > 0 && total === o.drivingTicks && total === o.coveredTicks, id, 'tempo descoberto')
      check(Number.isFinite(o.riskIndex) && !o.beyondHorizon, id, 'IR ou horizonte')
      if (r.meters >= 4000000 && r.meters <= 5000000) {
        long++
        if (requireStops) check(detail.stops?.length > 0, id, 'sem paradas')
      }
      let travel = 0
      let samples = 0
      const totals = Object.fromEntries(Object.keys(fields).map(k => [k, 0]))
      let end = -Infinity
      for (const [i, seg] of detail.itinerary.entries()) {
        const sid = id + '/T' + i
        const duration = ticks(seg.driving)
        travel += duration
        if (!duration) continue
        check(seg.ordinal === i && ticks(seg.covered) === duration, sid, 'trecho descoberto')
        check(seg.level != null && seg.peakIndex >= 0 && seg.peakIndex < seg.weather.length &&
          seg.weather[seg.peakIndex]?.observation?.factors?.overallLevel === seg.level, sid, 'pico inválido')
        let time = 0
        for (const { sample, observation } of seg.weather) {
          const f = observation.forecast
          const h = f.hour
          const k = sid + '/A' + samples++
          const dt = ticks(sample.drivingDuration)
          const instant = Date.parse(sample.hourUtc)
          const start = Date.parse(sample.startUtc)
          check(start >= end - 1 && start + dt / 1e4 <= instant + 3600001, k, 'sobreposição ou hora incorreta')
          end = start + dt / 1e4
          time += dt
          check(dt > 0 && sample.segmentIndex === i && Number.isFinite(instant) &&
            Math.floor(Date.parse(sample.startUtc) / 3600000) * 3600000 === instant, k, 'amostragem')
          check(f.status === 0 && f.error === 0 && h?.provider && Date.parse(h.validUtc) === instant,
            k, 'previsão inválida, estado ' + f.status + ', erro ' + f.error)
          check(observation.factors?.overallLevel != null, k, 'fator ausente')
          for (const [key, prop] of Object.entries(fields)) {
            if (Number.isFinite(h?.[prop])) totals[key] += dt
            else check(false, k, key)
          }
        }
        check(near(time, duration, seg.weather.length + 1), sid, 'duração das amostras divergente ' + (time - duration))
      }
      check(samples > 0 && near(travel, total, detail.itinerary.length), id, 'roteiro incompleto ' + (travel - total))
      for (const [key, value] of Object.entries(totals))
        check(near(value, total, samples) && o.freshTicks?.[key] === total, id, 'cobertura ' + key)
      rows.push({ route: r.route, slot: o.index, meters: r.meters, samples, drivingTicks: total,
        coveredTicks: o.coveredTicks, freshTicks: totals, ir: o.riskIndex })
    }
  }
  check(rows.length > 0, 'ensaio', 'sem opções verificadas')
  if (requireLong) check(long > 0, 'ensaio', 'falta rota viável de 4.000 a 5.000 km')
  if (issues.length) {
    const error = new Error(issues.length + ' inconsistências. ' + issues.slice(0, 12).join(' | '))
    error.issues = issues
    error.rows = rows
    throw error
  }
  return rows
}
