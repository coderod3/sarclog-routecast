import type { Report } from './api'

export type Progress = {
  total: number
  loaded: number
  pending: number
  pause?: 'access' | 'budget' | 'rate' | null
  resumeAt?: string | null
  causes: Record<string, number>
}

const missingWeather = (p?: Progress) =>
  p && p.loaded < p.total && Object.keys(p.causes).some((c) => c !== 'BeyondHorizon') ? p.total - p.loaded : 0
const missingRoad = (r: Report) => r.diagnostics?.unrequestedReferences ?? 0
export const incomplete = (r: Report) => missingWeather(r.progress) > 0 || missingRoad(r) > 0
export const advanced = (before: Report, after: Report) =>
  missingWeather(after.progress) < missingWeather(before.progress) || missingRoad(after) < missingRoad(before)

export function retryDelay(p: Progress | undefined, stalls: number, now = Date.now()) {
  if (!stalls) return 350
  const wait = Math.min(300000, 2500 * 2 ** stalls)
  const resume = p?.resumeAt ? Date.parse(p.resumeAt) - now + 100 : 0
  return Math.max(wait, Math.min(resume, 300000))
}

export function gapReason(r: Report) {
  const p = r.progress, n = missingWeather(p)
  if (!n) return 'Falta o pavimento de parte do caminho.'
  const what = n === 1 ? 'Falta 1 ponto da previsão' : 'Faltam ' + n + ' pontos da previsão'
  return what + (p?.pause === 'access' ? ': o provedor recusou a credencial.'
    : p?.pause === 'budget' ? ': o limite diário de consultas foi atingido.'
      : p?.pause === 'rate' ? ': o provedor pediu uma pausa.' : ': o provedor não respondeu.')
}
