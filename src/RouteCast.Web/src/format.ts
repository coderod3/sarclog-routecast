import type { Option, Restriction, Route, Segment } from './api'

const zone = 'America/Sao_Paulo'
const format = (options: Intl.DateTimeFormatOptions) => {
  const f = new Intl.DateTimeFormat('pt-BR', { timeZone: zone, ...options })
  return (value: string | number) => f.format(new Date(value))
}
export const time = format({ hour: '2-digit', minute: '2-digit' })
const weekday = format({ weekday: 'short', day: 'numeric', month: 'short' })
export const day = (v: string | number) => weekday(v).replace(/\./g, '').replace(' de ', ' ')
export const longDay = format({ weekday: 'long', day: 'numeric', month: 'long' })
const dateKey = format({ year: 'numeric', month: '2-digit', day: '2-digit' })
export const sameDay = (a: string | number, b: string | number) => dateKey(a) === dateKey(b)
export const moment = (v: string | number) => day(v) + ', ' + time(v)
export const relativeDay = (v: string | number) =>
  sameDay(v, Date.now()) ? 'Hoje' : sameDay(v, Date.now() + 86400000) ? 'Amanhã' : longDay(v)

export const digits = (x: number, precision = 1) =>
  x.toLocaleString('pt-BR', { maximumFractionDigits: precision })
export const money = (cents: number) => (cents / 100).toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' })
export const km = (meters: number) => digits(meters / 1000, meters < 100000 ? 1 : 0) + ' km'
export const stretch = (meters: number) => (meters < 1000 ? Math.max(1, Math.round(meters)) + ' m' : km(meters))
export const inputTime = (date: number) => new Date(date - 3 * 3600000).toISOString().slice(0, 16)
export const rawTime = (v: string) => new Date(v + '-03:00').toISOString()
export const elapsed = (start: string, end: string) => Date.parse(end) - Date.parse(start)
export function duration(ms: number) {
  const total = Math.round(ms / 60000), hours = Math.floor(total / 60), minutes = total % 60
  return hours ? hours + ' h' + (minutes ? ' ' + String(minutes).padStart(2, '0') : '') : minutes + ' min'
}
export function milliseconds(s: string) {
  const sign = s.startsWith('-') ? -1 : 1
  const [hours, minutes, seconds] = s.replace('-', '').split(':')
  const [h, d = 0] = hours.split('.').map(Number).reverse()
  return sign * ((d * 24 + h) * 3600 + Number(minutes) * 60 + Number(seconds)) * 1000
}
export function city(label?: string) {
  const parts = (label ?? '').split(/,\s*|\s-\s|\s·\s/).map((x) => x.trim())
  const state = parts.map((x) => /^[A-Z]{2}$/.test(x)).lastIndexOf(true)
  return state > 0 ? parts[state - 1] : (label ?? '')
}
export const overdue = (p: { status: number; departure?: string }) =>
  (p.status === 2 || p.status === 3) && !!p.departure && Date.parse(p.departure) < Date.now()

export const levels = ['Baixo', 'Moderado', 'Alto', 'Crítico']
export const levelName = (n?: number | null) => levels[n ?? -1] ?? 'Sem dados'
export const roads = ['Pista dupla', 'Pista simples', 'Serra', 'Não pavimentada']
export const categories = ['Refrigerados', 'Animais vivos', 'Grãos', 'Frágeis', 'Carga geral']
export const bodies = ['Fechada', 'Aberta', 'Enlonada']
export const detour = (x: number) => (x < 1 ? 'menos de 1 km' : 'cerca de ' + digits(x, 0) + ' km')
export const offerKinds = ['Espaço livre na viagem', 'Volta vazia', 'Oferta avulsa']
export const states = ['Rascunho', 'Analisada', 'Programada', 'Em alerta', 'Em andamento', 'Concluída', 'Cancelada']
export const notices = ['', 'amarelo', 'laranja', 'vermelho']
export const plans: Record<string, { name: string; routes: number }> = {
  Free: { name: 'Gratuito', routes: 5 },
  Intermediate: { name: 'Intermediário', routes: 50 },
  Scalable: { name: 'Escalável', routes: 50 },
}
export const activity = (a: string | number) =>
  ({ Break: 'Pausa', Meal: 'Refeição', DailyRest: 'Descanso diário', 1: 'Pausa', 2: 'Refeição', 3: 'Descanso diário' })[a] ??
  'Parada'
const messages: Record<string, string> = {
  WorseBand: 'O risco subiu de nível desde a aprovação.',
  IndexIncrease: 'O índice de risco aumentou 25 pontos ou mais desde a aprovação.',
  NewWarning: 'O INMET publicou um novo aviso para o trajeto.',
  Recovered: 'O risco voltou ao nível aprovado.',
  LateStart: 'O motorista ainda não confirmou o início da viagem.',
  Completed: 'Viagem concluída.',
  RouteShared: 'Você recebeu um novo roteiro.',
  TripRescheduled: 'O gestor mudou o horário desta viagem.',
  TripCancelled: 'O gestor cancelou esta viagem.',
  UsageNear: 'Sua empresa usou 80% das rotas do mês.',
  UsageReached: 'Sua empresa usou todas as rotas do mês.',
  UsageExcess: 'As próximas rotas do mês são cobradas como excedente.',
  PaymentFailed: 'O pagamento do plano não foi aprovado.',
  PlanEnded: 'A assinatura terminou. Sua empresa voltou ao plano Gratuito.',
  NewOpportunities: 'Há novas oportunidades de transporte.',
  InterestReceived: 'Uma empresa tem interesse. Aceite ou recuse.',
  ConnectionAccepted: 'Conexão aceita. O contato já está disponível.',
  ConnectionDeclined: 'A outra empresa recusou a conexão.',
  ConnectionClosed: 'Uma oportunidade em que você tinha interesse não está mais disponível.',
  ConnectionChanged: 'O horário de coleta de uma conexão mudou.',
  ConnectionCancelled: 'A viagem de uma conexão foi cancelada. Sua demanda voltou a ficar disponível.',
}
export const message = (code?: string | null) => messages[code ?? ''] ?? code ?? ''
export const events: Record<string, string> = {
  Approved: 'Aprovada e programada', Rescheduled: 'Reprogramada', Shared: 'Compartilhada com o motorista',
  Reevaluated: 'Previsão conferida, sem mudança', ForecastUnavailable: 'Previsão indisponível na conferência',
  Started: 'Viagem iniciada', StartedWithAlertAcknowledged: 'Iniciada com ciência do alerta', Completed: 'Viagem concluída',
  Cancelled: 'Cancelada', AlertAcknowledged: 'Alerta visto pelo gestor', RouteInvitationAccepted: 'Convite aceito pelo motorista',
  WorseBand: 'Alerta: risco subiu de nível', IndexIncrease: 'Alerta: índice aumentou', NewWarning: 'Alerta: novo aviso do INMET',
  LateStart: 'Início não confirmado no horário',
}

export function restriction(r: Restriction, total: number) {
  const where = r.startMeters < 1000 ? 'Na saída' : total - r.startMeters - r.meters < 1000 ? 'Na chegada' : 'No km ' + digits(r.startMeters / 1000, 0)
  return where + (r.meters > 0 ? ', por ' + km(r.meters) : '') + ': ' + (r.limits.join(', ') || 'passagem não permitida para este veículo') +
    (r.timeDependent ? ', em certos horários' : '')
}
export const requested = (route: Route) => route.options.find((o) => o.shift === '00:00:00')
export const index = (o?: Option | null) => (o?.riskIndex == null ? '—' : digits(o.riskIndex, 0))
export const peakOf = (s: Segment) => s.weather[s.peakIndex != null && s.weather[s.peakIndex] ? s.peakIndex : 0]
export function conditions(s: Segment) {
  const peak = peakOf(s)?.observation, h = peak?.forecast.hour, f = peak?.factors
  if (!h) return 'Sem previsão para a passagem'
  const list = [
    [f?.precipitation?.level, h.precipitationMmPerHour ? 'chuva de ' + digits(h.precipitationMmPerHour) + ' mm/h' : ''],
    [f?.wind?.level, h.gustKph != null || h.windKph != null ? 'rajada de ' + digits(Math.max(h.gustKph ?? 0, h.windKph ?? 0), 0) + ' km/h' : ''],
    [f?.visibility?.level, h.visibilityMeters != null ? 'visibilidade de ' + km(h.visibilityMeters) : ''],
    [f?.temperature?.level, h.temperatureCelsius != null ? digits(h.temperatureCelsius, 0) + ' °C' : ''],
  ] as [number | undefined, string][]
  const relevant = list.filter(([level, text]) => text && (level ?? 0) > 0).sort((a, b) => b[0]! - a[0]!)
  const text = relevant.map(([, x]) => x).join(', ')
  return text ? text.charAt(0).toUpperCase() + text.slice(1) : 'Tempo sem restrição'
}
