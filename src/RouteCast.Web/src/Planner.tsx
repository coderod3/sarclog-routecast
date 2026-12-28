import { useEffect, useRef, useState } from 'react'
import { ArrowDownUp, ArrowRight, Plus, Trash2 } from 'lucide-react'
import { api, ApiError, displayError } from './api'
import type { Draft, Place, Plan } from './api'
import { Address } from './Address'
import { go, useApp, useLoad } from './context'
import { categories, digits, inputTime, plans, rawTime } from './format'
import { PlacesMap } from './Map'
import { Alert, Failure, Field, Loading, Segmented } from './ui'

const steps = ['Traçando as rotas para o seu veículo', 'Consultando o clima em cada ponto do caminho', 'Conferindo pista e pavimento', 'Comparando os horários']

function suggestTarget(places: (Place | null)[], withStops: boolean) {
  const known = places.filter((p) => p !== null)
  const radians = Math.PI / 180
  const straight = known.slice(1).reduce((sum, b, i) => {
    const a = known[i]
    const x = (b.longitude - a.longitude) * Math.cos(((a.latitude + b.latitude) / 2) * radians)
    return sum + Math.hypot(x, b.latitude - a.latitude) * 111.200
  }, 0)
  const driving = (straight * 1.350) / 60
  const total = driving * 1.200 + Math.floor(driving / 8) * 11
  const hours = withStops ? Math.max(24, total + 14) : 12
  return inputTime(Math.ceil((Date.now() + hours * 3600000) / 3600000) * 3600000)
}

export function Planner({ id }: { id?: string }) {
  const { data, error, reload } = useLoad(
    () => (id ? api<Plan>('plans/' + id) : Promise.resolve(null)),
    'plan-' + (id ?? 'new'),
  )
  if (error) return <Failure error={error} retry={reload} />
  if (data === undefined) return <Loading />
  return <Form key={id ?? 'new'} plan={data} />
}

function Form({ plan }: { plan: Plan | null }) {
  const { catalog: c, reload } = useApp()
  const d: Partial<Draft> = plan?.draft ?? {}
  const usable = c.vehicles.filter((v) => v.tareKg)
  const [stops, setStops] = useState<{ key: string; place: Place | null }[]>(() =>
    [d.origin ?? null, ...(d.via ?? []), d.destination ?? null].map((place) => ({ key: crypto.randomUUID(), place })),
  )
  const [withStops, setMode] = useState(d.withStops ?? true)
  const [typed, setTarget] = useState(() => (d.target && Date.parse(d.target) > Date.now() ? inputTime(Date.parse(d.target)) : ''))
  const [windowHours, setWindow] = useState(d.windowHours ?? 6)
  const [vehicleId, setVehicle] = useState(d.vehicleId ?? (usable.length === 1 ? usable[0].id : ''))
  const [cargoId, setCargo] = useState(d.cargoId ?? '')
  const [driverId, setDriver] = useState(d.driverId ?? (c.drivers.length === 1 ? c.drivers[0].id : ''))
  const [load, setLoad] = useState(d.loadKg ? String(d.loadKg) : '')
  const [error, fail] = useState('')
  const [spent, spend] = useState(false)
  const [step, setStep] = useState(-1)
  const saved = useRef(plan && plan.status < 2 ? { id: plan.id, version: plan.version, data: '' } : null)
  const abort = useRef<AbortController | null>(null)
  const busy = step >= 0
  useEffect(() => () => abort.current?.abort(), [])
  useEffect(() => {
    if (step < 0 || step >= steps.length - 1) return
    const timer = setTimeout(() => setStep(step + 1), 2600)
    return () => clearTimeout(timer)
  }, [step])
  const vehicle = c.vehicles.find((v) => v.id === vehicleId)
  const places = stops.map((s) => s.place)
  const target = typed || suggestTarget(places, withStops)

  async function submit() {
    fail('')
    if (places.some((p) => !p)) return fail('Escolha cada local na lista de sugestões.')
    if (vehicle && Number(load) > vehicle.capacityKg)
      return fail('A carga passa da capacidade do veículo, de ' + digits(vehicle.capacityKg) + ' kg.')
    if (Date.parse(rawTime(target)) <= Date.now()) return fail('Escolha um horário futuro.')
    const ctrl = new AbortController()
    abort.current = ctrl
    setStep(0)
    try {
      const data = {
        origin: places[0], destination: places.at(-1), via: places.slice(1, -1), vehicleId, cargoId, driverId,
        loadKg: Number(load), volumeM3: null, withStops, windowHours, target: rawTime(target),
      }
      const encoded = JSON.stringify(data)
      if (saved.current?.data !== encoded) {
        const old = saved.current
        const answer = await api<{ id: string; version: number }>(
          'product/draft' + (old ? '?id=' + old.id + '&version=' + old.version : ''), data, 'POST', ctrl.signal,
        )
        saved.current = { ...answer, data: encoded }
      }
      const { id, version } = saved.current!
      try {
        await api('plans/' + id + '/analyze', { version, key: crypto.randomUUID() }, 'POST', ctrl.signal)
      } catch (e) {
        if (!(e instanceof ApiError && e.status === 202)) throw e
      }
      void reload()
      go('viagem/' + id)
    } catch (e) {
      if (e instanceof ApiError && e.data?.error === 'Quota') spend(true)
      else if (!ctrl.signal.aborted) fail(displayError(e))
      setStep(-1)
    }
  }

  return (
    <div className="planner">
      <form
        className="planner-form"
        onSubmit={(e) => {
          e.preventDefault()
          void submit()
        }}
      >
        <h1>{plan ? 'Editar viagem' : 'Nova viagem'}</h1>
        {!c.ready && <Alert>A análise depende das chaves da HERE e da Visual Crossing.</Alert>}
        <fieldset disabled={busy}>
          <div className="stops">
            {stops.map((stop, i) => {
              const middle = i > 0 && i < stops.length - 1
              return (
                <div className="stop" key={stop.key}>
                  <b aria-hidden="true">{i === 0 ? 'A' : middle ? i : 'B'}</b>
                  <Address
                    label={i === 0 ? 'Origem' : middle ? 'Passar por' : 'Destino'}
                    value={stop.place}
                    change={(place) => setStops((all) => all.map((s) => (s.key === stop.key ? { ...s, place } : s)))}
                  />
                  {middle && (
                    <button
                      type="button"
                      className="icon"
                      aria-label={'Remover parada ' + i}
                      onClick={() => setStops(stops.filter((s) => s.key !== stop.key))}
                    >
                      <Trash2 />
                    </button>
                  )}
                </div>
              )
            })}
            <div className="stop-actions">
              <button
                type="button"
                className="text"
                onClick={() =>
                  setStops([...stops.slice(0, -1), { key: crypto.randomUUID(), place: null }, stops.at(-1)!])
                }
              >
                <Plus /> Incluir parada
              </button>
              <button type="button" className="text" onClick={() => setStops([...stops].reverse())}>
                <ArrowDownUp /> Inverter
              </button>
            </div>
          </div>

          <Segmented
            label="Referência do horário"
            value={withStops}
            options={[[true, 'Chegar até'], [false, 'Sair às']]}
            change={setMode}
          />
          <div className="pair">
            <Field label={withStops ? 'Prazo de chegada' : 'Horário de saída'}>
              <input type="datetime-local" name="target" required value={target} onChange={(e) => setTarget(e.target.value)} />
            </Field>
            <Field label="Flexibilidade">
              <select name="windowHours" value={windowHours} onChange={(e) => setWindow(Number(e.target.value))}>
                {[0, 1, 2, 3, 4, 5, 6].map((h) => (
                  <option key={h} value={h}>
                    {h ? (withStops ? 'até ' + h + ' h antes' : '± ' + h + ' h') : 'só este horário'}
                  </option>
                ))}
              </select>
            </Field>
          </div>
          <p className="hint">
            {withStops
              ? 'Calculamos a saída já com pausas, refeição e descanso exigidos por lei.'
              : 'A chegada considera só o tempo ao volante, sem as paradas obrigatórias.'}
          </p>

          <div className="pair">
            <Field label="Veículo">
              <select name="vehicleId" required value={vehicleId} onChange={(e) => setVehicle(e.target.value)}>
                <option value="">Escolher</option>
                {c.vehicles.map((v) => (
                  <option key={v.id} value={v.id} disabled={!v.tareKg}>
                    {v.category} {v.plate}{v.units > 1 ? ' (' + v.units + ' unidades)' : ''}{v.tareKg ? '' : ' (completar medidas)'}
                  </option>
                ))}
              </select>
            </Field>
            <Field label="Motorista">
              <select name="driverId" required value={driverId} onChange={(e) => setDriver(e.target.value)}>
                <option value="">Escolher</option>
                {c.drivers.map((x) => (
                  <option key={x.id} value={x.id}>{x.name}</option>
                ))}
              </select>
            </Field>
            <Field label="Carga">
              <select name="cargoId" required value={cargoId} onChange={(e) => setCargo(e.target.value)}>
                <option value="">Escolher</option>
                {categories.map((name, i) => (
                  <optgroup key={name} label={name}>
                    {c.cargo.filter((x) => x.category === i).map((x) => (
                      <option key={x.id} value={x.id}>{x.name}</option>
                    ))}
                  </optgroup>
                ))}
              </select>
            </Field>
            <Field label="Peso da carga (kg)">
              <input
                type="number" name="loadKg" required min="1" max={vehicle?.capacityKg} value={load}
                placeholder={vehicle ? 'até ' + digits(vehicle.capacityKg) : ''}
                onChange={(e) => setLoad(e.target.value)}
              />
            </Field>
          </div>
        </fieldset>
        {error && <Alert>{error}</Alert>}
        {spent && (
          <Alert action={<a className="button" href="#/assinatura">Ver planos</a>}>
            <strong>As {plans[c.plan]?.routes} rotas do seu plano neste mês acabaram.</strong> A viagem ficou salva como rascunho. Mude de plano para analisar agora ou espere o próximo mês.
          </Alert>
        )}
        {c.plan === 'Scalable' && c.used >= plans.Scalable.routes && (
          <p className="hint" data-testid="excess">Você já usou as {plans.Scalable.routes} rotas incluídas no mês. Esta análise será cobrada como excedente, R$ 2,20.</p>
        )}
        <div className="planner-submit">
          {busy ? (
            <button
              type="button"
              key="cancel"
              onClick={(e) => {
                e.preventDefault()
                abort.current?.abort()
                setStep(-1)
              }}
            >
              Cancelar
            </button>
          ) : (
            <button key="go" className="primary" disabled={!c.ready}>
              Analisar viagem <ArrowRight />
            </button>
          )}
        </div>
      </form>
      <div className="planner-map">
        <PlacesMap places={places} />
        {busy && (
          <div className="working" role="status">
            <div className="road"><i /></div>
            <strong>{steps[step]}</strong>
            <small>Rotas longas levam até 15 segundos.</small>
          </div>
        )}
      </div>
    </div>
  )
}
