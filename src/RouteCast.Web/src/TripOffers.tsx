import { useState } from 'react'
import { Handshake } from 'lucide-react'
import { displayError } from './api'
import type { Plan, Vehicle } from './api'
import { publish, spaces, useBoard } from './board'
import type { Kind } from './board'
import { useApp } from './context'
import { digits, offerKinds } from './format'
import { Alert, Dialog, Field } from './ui'


function limit(kind: Kind, plan: Plan, vehicle: Vehicle) {
  const kg = Math.min(vehicle.capacityKg, vehicle.grossKg - vehicle.tareKg)
  return kind === 1 ? { kg, volume: vehicle.capacityCubicMeters, known: true }
    : { kg: kg - plan.draft.loadKg, volume: vehicle.capacityCubicMeters - (plan.draft.volumeM3 ?? 0), known: plan.draft.volumeM3 != null }
}

export function SpaceFields({ kind, plan, vehicle }: { kind: Kind; plan: Plan; vehicle: Vehicle }) {
  const free = limit(kind, plan, vehicle)
  return (
    <div className="pair">
      <Field label="Peso livre (kg)">
        <input type="number" name={'kg' + kind} required min="0.1" max={free.kg} step="any" defaultValue={free.kg} />
      </Field>
      <Field label="Volume livre (m³)" hint={free.known ? undefined : 'O volume da sua carga não foi informado.'}>
        <input type="number" name={'volume' + kind} required min="0.1" max={free.volume} step="any" defaultValue={free.known ? free.volume : undefined}
          placeholder={'até ' + digits(free.volume)} />
      </Field>
    </div>
  )
}

const texts = ['Oferecer o espaço livre desta viagem', 'Oferecer a volta vazia'] as const

export function OfferChoices({ plan, vehicle }: { plan: Plan; vehicle: Vehicle }) {
  const [chosen, choose] = useState<Kind[]>([])
  return (
    <div className="offer-choices">
      {([0, 1] as const).filter((kind) => limit(kind, plan, vehicle).kg > 0).map((kind) => (
        <div key={kind} className="offer-choice">
          <div className="checks"><label>
            <input type="checkbox" checked={chosen.includes(kind)}
              onChange={(e) => choose(e.target.checked ? [...chosen, kind] : chosen.filter((x) => x !== kind))} />
            {texts[kind]}
          </label></div>
          {chosen.includes(kind) && <SpaceFields kind={kind} plan={plan} vehicle={vehicle} />}
        </div>
      ))}
    </div>
  )
}

export function TripOffers({ plan, vehicle }: { plan: Plan; vehicle?: Vehicle }) {
  const { notify } = useApp()
  const { data, reload } = useBoard()
  const [kind, open] = useState<Kind | null>(null)
  const [busy, wait] = useState(false)
  const [error, fail] = useState('')
  if (!data || !vehicle) return null
  const mine = data.offers.filter((x) => x.planId === plan.id)
  const missing = ([0, 1] as const).filter((k) => !mine.some((x) => x.kind === k) && limit(k, plan, vehicle).kg > 0 &&
    (k === 1 || Date.parse(plan.departure ?? '') > Date.now()))
  if (!mine.length && !missing.length) return null
  return (
    <section className="trip-offers">
      <div>
        <h2><Handshake aria-hidden="true" /> Conexões desta viagem</h2>
        {mine.length ? mine.map((x) => (
          <p key={x.id}>
            {offerKinds[x.kind]}: {x.status === 1 ? 'espaço preenchido' : digits(x.kg) + ' kg e ' + digits(x.cubicMeters) + ' m³ livres'}
            {x.connected ? ', ' + x.connected + (x.connected === 1 ? ' conexão fechada' : ' conexões fechadas') : ''}
            {x.matches ? <>, <a href="#/conexoes">{x.matches} {x.matches === 1 ? 'oportunidade' : 'oportunidades'}</a></> : ''}
          </p>
        )) : <p>Ofereça o espaço que sobra ou a volta vazia para outras empresas.</p>}
      </div>
      <div className="actions">
        {missing.map((k) => <button key={k} onClick={() => { fail(''); open(k) }}>{texts[k].replace(' desta viagem', '')}</button>)}
      </div>
      {kind != null && (
        <Dialog title={texts[kind]} close={() => open(null)}>
          <form
            onSubmit={(e) => {
              e.preventDefault()
              const list = spaces(new FormData(e.currentTarget))
              wait(true)
              fail('')
              publish(plan.id, list).then(() => {
                open(null)
                notify('Oferta publicada')
                reload()
              }, (x) => fail(displayError(x))).finally(() => wait(false))
            }}
          >
            <p>{kind === 1 ? 'Calculamos a rota de volta a partir da chegada prevista.' : 'Só empresas com carga no mesmo caminho e na mesma data veem a oferta.'}</p>
            <SpaceFields kind={kind} plan={plan} vehicle={vehicle} />
            {error && <Alert>{error}</Alert>}
            <button className="primary" disabled={busy}>{busy ? 'Publicando' : 'Publicar oferta'}</button>
          </form>
        </Dialog>
      )}
    </section>
  )
}
