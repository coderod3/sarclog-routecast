import { api } from './api'
import type { Connections, Match } from './api'
import { useLoad } from './context'

export type Kind = 0 | 1
export type Space = { kind: Kind; kg: number; cubicMeters: number }

export const useBoard = () => useLoad(() => api<Connections>('connections'), 'connections')

export const matchState = (x: Match) =>
  x.status === 1 ? (x.interested ? 'Aguardando resposta' : 'Interesse recebido')
    : ['Nova', '', 'Conectada', 'Recusada', 'Expirada', 'Indisponível', 'Cancelada'][x.status]

export const spaces = (data: FormData): Space[] =>
  ([0, 1] as const).filter((kind) => data.has('kg' + kind))
    .map((kind) => ({ kind, kg: Number(data.get('kg' + kind)), cubicMeters: Number(data.get('volume' + kind)) }))

export async function publish(plan: string, list: Space[]) {
  for (const space of list) await api('connections/offers', { ...space, planId: plan })
}
