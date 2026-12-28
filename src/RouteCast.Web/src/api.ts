import { city, moment } from './format'

export type Point = { latitude: number; longitude: number }
export type Place = Point & { label: string }
export type Vehicle = {
  id: string
  category: string
  plate: string
  capacityKg: number
  capacityCubicMeters: number
  heightCm: number
  widthCm: number
  lengthCm: number
  tareKg: number
  grossKg: number
  high: boolean
  refrigerated: boolean
  body: number
  units: number
}
export type Catalog = {
  scope?: string
  ai?: boolean
  ready: boolean
  company: string
  phone: string | null
  self: string
  plan: string
  kind: number
  dailyHours: number
  meal: boolean
  leadMinutes: number
  used: number
  calls: { search: number; routing: number; weather: number }
  vehicles: Vehicle[]
  drivers: { id: string; name: string; phone: string | null }[]
  cargo: { id: string; category: number; name: string }[]
}
export type Draft = {
  via?: Place[] | null
  windowHours?: number
  origin: Place | null
  destination: Place | null
  vehicleId: string
  cargoId: string
  driverId: string
  loadKg: number
  volumeM3: number | null
  withStops: boolean
  target: string
}
export type Plan = {
  id: string
  version: number
  draft: Draft
  target: string
  departure?: string
  status: number
  level: number | null
  approved: string | null
  latest: string | null
  failure?: string
  alertReason?: string | null
  stale?: boolean
  due?: string | null
  intent?: string | null
  started?: string | null
  finished?: string | null
  shared?: boolean
  opened?: string | null
  events?: { action: string; at: string; systemActor: boolean; criticalAccepted: boolean }[]
}
export type Clash = { kind: string; planId: string; from: string; to: string; departure: string; arrival: string; units: number }
export type Option = {
  clash?: Clash | null
  approvable?: boolean
  exposure: number[]
  recoverable?: boolean
  issue?: string | null
  retryAfter?: string | null
  drivingTicks?: number
  coveredTicks?: number
  freshTicks?: Record<string, number>
  coveredMeters?: number
  missing?: string[]
  weatherPercent?: number
  roadPercent?: number
  alertsPercent?: number
  meteorologicalPeak?: number | null
  id: string
  index: number
  alternativeId: string
  departure: string
  arrival: string
  shift: string
  feasible: boolean
  comparable: boolean
  recommended: boolean
  riskIndex: number | null
  level: number | null
  beyondHorizon: boolean
}
export type Route = {
  bestShifts?: string[]
  route?: number
  geometry: Point[][]
  options: Option[]
  blocked: boolean
  beyondSevenDays: boolean
  notices: string[]
  restrictions?: Restriction[] | null
  meters: number
  driving: string
  continuousWarning: boolean
}
export type Restriction = { at: Point; startMeters: number; meters: number; limits: string[]; timeDependent: boolean }
export type Report = {
  id: string
  version: number
  created: string
  expiresUtc: string
  advisory: string
  routes: Route[]
  progress?: import('./progress').Progress
  diagnostics?: { pavement: string; budgetExhausted: boolean; unrequestedReferences?: number }
}
export type Weather = {
  validUtc: string
  retrievedUtc: string
  provider: string
  precipitationMmPerHour: number | null
  windKph: number | null
  gustKph: number | null
  visibilityMeters: number | null
  temperatureCelsius: number | null
}
export type Segment = {
  peakIndex?: number
  missing?: string[]
  complete?: boolean
  explanation?: string
  place?: string | null
  condition?: string
  advice?: string | null
  retrieved?: string | null
  ordinal: number
  points: Point[]
  meters: number
  start: string
  end: string
  level: number | null
  driving: string
  covered: string
  road: { road: { type: number | null; reason: string }; meteorologicalPeak: number | null }
  weather: {
    observation: {
      forecast: {
        status: number
        error: number
        hour: Weather | null
        inmetUtc?: string
        inmetComplete?: boolean
        notice?: { id?: string; color: number; from: string; until: string }
      }
      factors?: {
        precipitation: { level: number } | null
        wind: { level: number } | null
        visibility: { level: number } | null
        temperature?: { level: number } | null
        vibrationMinimum: number
      }
    }
  }[]
}
export type SegmentAlert = {
  id: string
  due: string
  entry: string
  until: string
  segment: number
  place: string | null
  condition: string
  level: number
  message: string
  readAt: string | null
}
export type Detail = {
  alerts?: SegmentAlert[] | null
  summary?: string
  itinerary: Segment[]
  stops: { activity: string | number; segment: number; start: string; end: string }[]
  sources?: string[]
  created?: string
  notices: string[]
  operation?: {
    version: number
    status: number
    departure: string
    arrival: string
    delay: string
    stale: boolean
    alertReason: string | null
    started: string | null
    finished: string | null
  }
}
export type Match = {
  id: string
  status: number
  supplier: boolean
  company: string
  interested: boolean | null
  kind: number
  planId: string | null
  from: string
  to: string
  routeFrom: string
  routeTo: string
  departure: string
  arrival: string
  pickupAt: string
  pickupFrom: string
  pickupUntil: string
  detourKm: number
  utilization: number
  riskIndex: number
  level: number
  score: number
  category: number
  kg: number
  cubicMeters: number
  vehicle: string
  body: number
  refrigerated: boolean
  checked: string | null
  decidedAt: string | null
}
export type MatchDetail = {
  opportunity: Match
  path: Point[]
  pickup: Point
  delivery: Point
  contact: { name: string; email: string; phone: string | null; company: string } | null
}
export type Offer = {
  id: string
  planId: string | null
  vehicleId: string
  kind: number
  status: number
  from: string
  to: string
  departure: string
  arrival: string
  kg: number
  cubicMeters: number
  ready: boolean
  matches: number
  connected: number
}
export type Demand = {
  id: string
  cargoId: string
  status: number
  expired: boolean
  origin: Place
  destination: Place
  pickupFrom: string
  pickupUntil: string
  kg: number
  cubicMeters: number
  matches: number
}
export type Connections = { limit: number | null; used: number; opportunities: Match[]; offers: Offer[]; demands: Demand[] }
const server = (import.meta.env.VITE_API_URL ?? '').replace(/(\/api)?\/?$/, '')
let token = ''
export const sign = (value: string) => {
  token = value
}
export async function api<T>(
  path: string,
  body?: unknown,
  method = body === undefined ? 'GET' : 'POST',
  signal?: AbortSignal,
): Promise<T> {
  const current = token
  const res = await fetch(server + '/api/registry/' + path, {
    method,
    signal,
    headers: {
      ...(token ? { Authorization: 'Bearer ' + token } : {}),
      ...(body === undefined ? {} : { 'Content-Type': 'application/json' }),
    },
    body: JSON.stringify(body),
  })
  if (res.status === 401 && token && token === current) {
    sign('')
    window.dispatchEvent(new Event('expired'))
  }
  let data = null
  if (res.status !== 204) {
    try {
      data = JSON.parse(await res.text(), (_, v) =>
        v && typeof v === 'object' && !Array.isArray(v)
          ? Object.fromEntries(
              Object.entries(v).map(([k, x]) => [k.charAt(0).toLowerCase() + k.slice(1), x]),
            )
          : v,
      )
    } catch {
      if (res.ok && res.status !== 202) throw new ApiError(502, null, 'O servidor enviou uma resposta inválida.')
    }
  }
  if (!res.ok || res.status === 202) throw new ApiError(res.status, data, explain(res.status, data, path))
  return data as T
}

export class ApiError extends Error {
  status: number
  data: Record<string, unknown> | null
  constructor(status: number, data: Record<string, unknown> | null, message: string) {
    super(message)
    this.status = status
    this.data = data
  }
}

const busy = (c: Clash) => city(c.from) + ' → ' + city(c.to) + ', de ' + moment(c.departure) + ' até ' + moment(c.arrival)

function explain(status: number, data: Record<string, unknown> | null, path: string) {
  const clash = data?.clash as Clash | undefined
  const known: Record<string, string> = {
    WeatherBudget:
      'O limite diário de previsões não cobre esta viagem, que exige previsão em ' +
      data?.requiredLocations + ' locais. Nenhuma rota do plano foi consumida.',
    Quota: 'As rotas do seu plano neste mês acabaram.',
    InvalidPlace: 'Selecione a origem e o destino nas sugestões.',
    SamePlace: 'Escolha dois locais diferentes.',
    InvalidDate: 'Escolha uma data nos próximos 365 dias.',
    NoDriver: 'Cadastre um motorista antes de planejar a viagem.',
    RoutingFailed: 'O serviço de rotas não respondeu. A viagem ficou salva como rascunho.',
    AssignmentChanged: 'O cadastro usado nesta viagem mudou. Planeje novamente.',
    RescheduleRejected: 'Este horário não pode ser programado. Escolha outro.',
    Capacity: 'O peso e o volume precisam caber no espaço livre do veículo.',
    VehicleDimensions: 'Complete as medidas do veículo no cadastro antes de publicar.',
    InvalidWindow: 'O prazo de coleta precisa terminar depois do início e ainda não ter passado.',
    ReturnRouteFailed: 'O serviço de rotas não respondeu. Nada foi publicado. Tente de novo.',
    RouteBlocked: 'Não há rota liberada para este veículo nesse caminho.',
    RouteTooLong: 'A viagem é longa demais para calcular as paradas obrigatórias.',
    AlreadyOffered: 'Esta viagem já tem uma oferta desse tipo.',
    ConnectionLimit: 'O plano Gratuito fecha uma conexão por mês, e a deste mês já está em uso.',
    OpportunityExpired: 'A data da coleta já passou. Esta oportunidade expirou.',
    PendingInterest: 'Outra empresa tem interesse nesta demanda. Responda antes de alterar.',
    DriverBusy: clash ? 'O motorista já tem viagem nesse horário: ' + busy(clash) + '. Escolha outro horário ou outra pessoa.' : '',
    VehicleBusy: clash ? (clash.units > 1 ? 'As ' + clash.units + ' unidades deste veículo já estão' : 'Este veículo já está') +
      ' em viagem nesse horário: ' + busy(clash) + '. Escolha outro horário ou outro veículo.' : '',
    UnitsInUse: 'Há ' + data?.used + ' viagens programadas ao mesmo tempo com este veículo. Mantenha pelo menos ' + data?.used + ' unidades.',
    WrongPassword: 'A senha atual não confere.',
    PushRejected: 'O serviço de notificações não aceitou o envio. Desative e ative de novo neste aparelho.',
    BillingUnavailable: 'O pagamento ainda não está disponível.',
    BillingFailed: 'O serviço de pagamento não respondeu. Nada foi cobrado. Tente de novo.',
    Deferred: 'A partida está além da previsão disponível. A análise será feita quando houver dados.',
  }
  const messages: Record<number, string> = {
    400: 'Confira os campos informados.',
    401: path.startsWith('accounts/') ? 'E-mail ou senha incorretos.' : 'Sua sessão expirou.',
    403: path === 'accounts/login' ? 'Conta inativa. Fale com o gestor da empresa.' : 'Seu perfil não permite esta ação.',
    404: 'Este registro não está disponível.',
    409: 'Os dados mudaram ou a ação não é mais permitida. Atualize a página.',
    429: 'Muitas consultas seguidas. Aguarde um minuto.',
    503: 'Este serviço ainda não está configurado.',
  }
  return known[String(data?.error)] ?? messages[status] ?? 'Falha no servidor. Tente novamente.'
}

export const displayError = (e: unknown) =>
  e instanceof ApiError ? e.message
    : e instanceof TypeError ? 'Sem conexão com o servidor.'
      : e instanceof Error ? e.message : 'Não foi possível concluir.'

export async function download(path: string, name: string) {
  const res = await fetch(server + '/api/registry/' + path, { headers: { Authorization: 'Bearer ' + token } })
  if (!res.ok) throw new ApiError(res.status, null, explain(res.status, null, path))
  const link = document.createElement('a')
  link.href = URL.createObjectURL(await res.blob())
  link.download = name
  link.click()
  setTimeout(() => URL.revokeObjectURL(link.href), 1000)
}

export const analysis = (plan: string, id: string) => 'plans/' + plan + '/analyses/' + id + '/report'
export const option = (plan: string, id: string) => 'plans/' + plan + '/options/' + id
