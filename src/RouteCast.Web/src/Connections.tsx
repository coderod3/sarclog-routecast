import { useEffect, useRef, useState } from 'react'
import { ArrowRight, Check, Mail, Phone, Plus, X } from 'lucide-react'
import { Address } from './Address'
import { api, displayError } from './api'
import type { Connections as Board, Demand, Match, MatchDetail, Offer, Place } from './api'
import { go, useApp, useLoad } from './context'
import { matchState, useBoard } from './board'
import { bodies, categories, city, day, detour, digits, inputTime, levelName, moment, offerKinds, rawTime, time } from './format'
import { ConnectionMap, PlacesMap } from './Map'
import { Alert, Dialog, Empty, Failure, Field, Level, Loading, PageHead, Segmented } from './ui'

const refreshMs = 30000

function useRefresh(reload: () => void) {
  const latest = useRef(reload)
  useEffect(() => {
    latest.current = reload
  })
  useEffect(() => {
    const timer = setInterval(() => !document.hidden && latest.current(), refreshMs)
    return () => clearInterval(timer)
  }, [])
}

const amount = (kg: number, volume: number) => digits(kg) + ' kg, ' + digits(volume) + ' m³'

export function Connections({ id, target }: { id?: string; target?: string }) {
  if (id === 'nova') return <Publish demand={target} />
  if (id && id !== 'ofertas' && id !== 'demandas') return <Opportunity key={id} id={id} />
  return <Lists tab={id ?? ''} />
}

function Lists({ tab }: { tab: string }) {
  const { data, error, reload } = useBoard()
  useRefresh(reload)
  return (
    <>
      <PageHead title="Conexões" sub="Espaço livre nos caminhões de uma empresa para a carga de outra.">
        <a className="button primary" href="#/conexoes/nova"><Plus aria-hidden="true" /> Nova oferta ou demanda</a>
      </PageHead>
      <div className="filters">
        <Segmented
          label="Conexões"
          value={tab}
          options={[['', 'Oportunidades'], ['ofertas', 'Ofertas'], ['demandas', 'Demandas']]}
          change={(x) => go('conexoes' + (x && '/' + x))}
        />
      </div>
      <Failure error={error} retry={reload} />
      {!data ? !error && <Loading /> : tab === 'ofertas' ? <Offers items={data.offers} reload={reload} />
        : tab === 'demandas' ? <Demands items={data.demands} reload={reload} /> : <Opportunities data={data} />}
    </>
  )
}

function Opportunities({ data }: { data: Board }) {
  return (
    <>
      {data.limit != null && (
        <p className="hint">
          O plano Gratuito fecha {data.limit} conexão por mês. {data.used >= data.limit ? 'A deste mês já está em uso.' : 'A deste mês está livre.'}
        </p>
      )}
      {data.opportunities.length ? <MatchList items={data.opportunities} /> : (
        <Empty title="Nenhuma oportunidade agora">
          <p>
            Publique o espaço livre de um caminhão ou uma carga a transportar. Avisamos quando outra empresa combinar em trajeto,
            data, capacidade e risco.
          </p>
        </Empty>
      )}
    </>
  )
}

export function MatchList({ items }: { items: Match[] }) {
  return (
    <ul className="matches">
      {items.map((x) => (
        <li key={x.id}>
          <a href={'#/conexoes/' + x.id}>
            <time><small>{day(x.pickupAt)}</small>{time(x.pickupAt)}</time>
            <span className="to">
              <strong>{city(x.from)} → {city(x.to)}</strong>
              <small>{x.supplier ? 'Carga de ' : 'Transporte por '}{x.company}</small>
            </span>
            <span className="load">
              {categories[x.category]}, {digits(x.kg)} kg
              <small>desvio de {detour(x.detourKm)}</small>
            </span>
            <Level level={x.level} />
            <span className={'tag t' + x.status}>{matchState(x)}</span>
            <span className="score"><strong>{digits(x.score, 0)}</strong><small>de 100</small></span>
          </a>
        </li>
      ))}
    </ul>
  )
}

function useAction(done: () => void) {
  const { notify } = useApp()
  const [busy, wait] = useState(false)
  const [error, fail] = useState('')
  const run = async (work: () => Promise<unknown>, text: string) => {
    wait(true)
    fail('')
    try {
      await work()
      notify(text)
      done()
    } catch (e) {
      fail(displayError(e))
    } finally {
      wait(false)
    }
  }
  return { busy, error, run }
}

function Offers({ items, reload }: { items: Offer[]; reload: () => void }) {
  const { catalog: c } = useApp()
  const [editing, edit] = useState<Offer | null>(null)
  const { busy, error, run } = useAction(() => {
    edit(null)
    reload()
  })
  if (!items.length)
    return (
      <Empty title="Nenhuma oferta aberta">
        <p>Ao programar uma viagem, ofereça o espaço que sobra ou a volta vazia. Também dá para publicar uma oferta avulsa.</p>
      </Empty>
    )
  return (
    <>
      {error && !editing && <Alert>{error}</Alert>}
      <ul className="posts">
        {items.map((x) => (
          <li key={x.id}>
            <div>
              <small>{offerKinds[x.kind]}</small>
              <strong>{city(x.from)} → {city(x.to)}</strong>
              <span>Saída {moment(x.departure)}, {c.vehicles.find((v) => v.id === x.vehicleId)?.plate}</span>
            </div>
            <div>
              <strong>{x.status === 1 ? 'Espaço preenchido' : amount(x.kg, x.cubicMeters) + ' livres'}</strong>
              <small>{x.ready ? combined(x.matches, x.connected) : 'Sem previsão completa ainda. Combinamos assim que houver.'}</small>
            </div>
            <div className="actions">
              {x.planId && <a className="button" href={'#/viagem/' + x.planId}>Ver viagem</a>}
              <button onClick={() => edit(x)}>Alterar espaço</button>
              <button className="text danger" disabled={busy} onClick={() => run(() => api('connections/offers/' + x.id, undefined, 'DELETE'), 'Oferta encerrada')}>
                Encerrar
              </button>
            </div>
          </li>
        ))}
      </ul>
      {editing && (
        <Dialog title="Alterar espaço livre" close={() => edit(null)}>
          <form
            onSubmit={(e) => {
              e.preventDefault()
              const f = new FormData(e.currentTarget)
              void run(() => api('connections/offers/' + editing.id, { kg: Number(f.get('kg')), cubicMeters: Number(f.get('volume')) }, 'PUT'), 'Espaço alterado')
            }}
          >
            <p>Informe o que ainda está livre, sem contar conexões já fechadas.</p>
            <div className="pair">
              <Field label="Peso livre (kg)"><input type="number" name="kg" required min="0.1" step="any" defaultValue={editing.kg || ''} /></Field>
              <Field label="Volume livre (m³)"><input type="number" name="volume" required min="0.1" step="any" defaultValue={editing.cubicMeters || ''} /></Field>
            </div>
            {error && <Alert>{error}</Alert>}
            <button className="primary" disabled={busy}>Salvar</button>
          </form>
        </Dialog>
      )}
    </>
  )
}

const combined = (matches: number, connected = 0) =>
  [matches ? matches + (matches === 1 ? ' oportunidade' : ' oportunidades') : 'Nenhuma oportunidade ainda',
    connected && connected + (connected === 1 ? ' conexão fechada' : ' conexões fechadas')].filter(Boolean).join(', ')

function Demands({ items, reload }: { items: Demand[]; reload: () => void }) {
  const { catalog: c } = useApp()
  const { busy, error, run } = useAction(reload)
  if (!items.length)
    return <Empty title="Nenhuma demanda aberta"><p>Informe a carga que precisa transportar e nós procuramos um caminhão que já faça o caminho.</p></Empty>
  return (
    <>
      {error && <Alert>{error}</Alert>}
      <ul className="posts">
        {items.map((x) => (
          <li key={x.id}>
            <div>
              <small>{c.cargo.find((k) => k.id === x.cargoId)?.name}, {amount(x.kg, x.cubicMeters)}</small>
              <strong>{city(x.origin.label)} → {city(x.destination.label)}</strong>
              <span>Coleta de {moment(x.pickupFrom)} a {moment(x.pickupUntil)}</span>
            </div>
            <div>
              <strong>{x.status === 1 ? 'Transporte combinado' : x.expired ? 'Prazo de coleta encerrado' : combined(x.matches)}</strong>
            </div>
            {x.status === 0 && (
              <div className="actions">
                <a className="button" href={'#/conexoes/nova/' + x.id}>Alterar</a>
                <button className="text danger" disabled={busy} onClick={() => run(() => api('connections/demands/' + x.id, undefined, 'DELETE'), 'Demanda encerrada')}>
                  Encerrar
                </button>
              </div>
            )}
          </li>
        ))}
      </ul>
    </>
  )
}

function Publish({ demand }: { demand?: string }) {
  const { data, error, reload } = useBoard()
  if (!demand) return <PublishForm />
  if (!data) return error ? <Failure error={error} retry={reload} /> : <Loading />
  const found = data.demands.find((x) => x.id === demand)
  return found ? <PublishForm saved={found} /> : <Empty title="Demanda não encontrada"><a className="button" href="#/conexoes/demandas">Voltar</a></Empty>
}

function PublishForm({ saved }: { saved?: Demand }) {
  const { catalog: c, reload, notify } = useApp()
  const [need, setNeed] = useState(true)
  const [from, setFrom] = useState<Place | null>(saved?.origin ?? null)
  const [to, setTo] = useState<Place | null>(saved?.destination ?? null)
  const [vehicleId, setVehicle] = useState('')
  const [error, fail] = useState('')
  const [busy, wait] = useState(false)
  const [now] = useState(() => Date.now())
  const vehicle = c.vehicles.find((v) => v.id === vehicleId)
  const at = (value: string | undefined, hours: number) => inputTime(value ? Date.parse(value) : Math.ceil(now / 3600000 + hours) * 3600000)

  async function submit(form: HTMLFormElement) {
    if (!from || !to) return fail('Selecione a origem e o destino nas sugestões.')
    const f = new FormData(form)
    const text = (name: string) => String(f.get(name))
    const shared = { origin: from, destination: to, kg: Number(f.get('kg')), cubicMeters: Number(f.get('volume')) }
    wait(true)
    fail('')
    try {
      if (need)
        await api('connections/demands' + (saved ? '/' + saved.id : ''), {
          ...shared, cargoId: f.get('cargoId'), pickupFrom: rawTime(text('pickupFrom')), pickupUntil: rawTime(text('pickupUntil')),
        }, saved ? 'PUT' : 'POST')
      else {
        await api('connections/offers', { ...shared, kind: 2, vehicleId, departure: rawTime(text('departure')) })
        void reload()
      }
      notify(saved ? 'Demanda alterada' : need ? 'Demanda publicada' : 'Oferta publicada')
      go(need ? 'conexoes/demandas' : 'conexoes/ofertas')
    } catch (e) {
      fail(displayError(e))
      wait(false)
    }
  }

  return (
    <div className="planner">
      <form
        className="planner-form"
        onSubmit={(e) => {
          e.preventDefault()
          void submit(e.currentTarget)
        }}
      >
        <h1>{saved ? 'Alterar demanda' : need ? 'Nova demanda' : 'Nova oferta'}</h1>
        <fieldset disabled={busy}>
          {!saved && <Segmented label="Tipo de publicação" value={need} options={[[true, 'Preciso de transporte'], [false, 'Tenho espaço livre']]} change={setNeed} />}
          <div className="stops">
            <div className="stop"><b aria-hidden="true">A</b><Address label={need ? 'Coleta' : 'Origem'} value={from} change={setFrom} /></div>
            <div className="stop"><b aria-hidden="true">B</b><Address label={need ? 'Entrega' : 'Destino'} value={to} change={setTo} /></div>
          </div>
          {need ? (
            <>
              <div className="pair">
                <Field label="Coletar a partir de"><input type="datetime-local" name="pickupFrom" required defaultValue={at(saved?.pickupFrom, 12)} /></Field>
                <Field label="Coletar até"><input type="datetime-local" name="pickupUntil" required defaultValue={at(saved?.pickupUntil, 60)} /></Field>
              </div>
              <Field label="Carga">
                <select name="cargoId" required defaultValue={saved?.cargoId ?? ''}>
                  <option value="">Escolher</option>
                  {categories.map((name, i) => (
                    <optgroup key={name} label={name}>
                      {c.cargo.filter((x) => x.category === i).map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}
                    </optgroup>
                  ))}
                </select>
              </Field>
            </>
          ) : (
            <div className="pair">
              <Field label="Saída prevista"><input type="datetime-local" name="departure" required defaultValue={at(undefined, 24)} /></Field>
              <Field label="Veículo">
                <select name="vehicleId" required value={vehicleId} onChange={(e) => setVehicle(e.target.value)}>
                  <option value="">Escolher</option>
                  {c.vehicles.map((v) => (
                    <option key={v.id} value={v.id} disabled={!v.tareKg}>{v.category} {v.plate}{v.tareKg ? '' : ' (completar medidas)'}</option>
                  ))}
                </select>
              </Field>
            </div>
          )}
          <div className="pair">
            <Field label={need ? 'Peso (kg)' : 'Peso livre (kg)'}>
              <input type="number" name="kg" required min="0.1" step="any" max={need ? undefined : vehicle?.capacityKg} defaultValue={saved?.kg}
                placeholder={!need && vehicle ? 'até ' + digits(vehicle.capacityKg) : ''} />
            </Field>
            <Field label={need ? 'Volume (m³)' : 'Volume livre (m³)'}>
              <input type="number" name="volume" required min="0.1" step="any" max={need ? undefined : vehicle?.capacityCubicMeters} defaultValue={saved?.cubicMeters}
                placeholder={!need && vehicle ? 'até ' + digits(vehicle.capacityCubicMeters) : ''} />
            </Field>
          </div>
          <p className="hint">
            {need ? 'Antes do aceite, a outra empresa vê só as cidades, a carga e o prazo.'
              : 'Para o espaço que sobra em uma viagem programada ou para a volta vazia, publique pela página da viagem.'}
          </p>
        </fieldset>
        {error && <Alert>{error}</Alert>}
        <div className="planner-submit">
          <button className="primary" disabled={busy}>{busy ? 'Procurando combinações' : saved ? 'Salvar demanda' : 'Publicar'} <ArrowRight /></button>
        </div>
      </form>
      <div className="planner-map"><PlacesMap places={[from, to]} /></div>
    </div>
  )
}

function Opportunity({ id }: { id: string }) {
  const { data, error, reload } = useLoad(() => api<MatchDetail>('connections/' + id), 'connection-' + id)
  const { busy, error: failure, run } = useAction(reload)
  useRefresh(reload)
  if (!data) return error ? <Failure error={error} retry={reload} /> : <Loading label="Abrindo a oportunidade" />
  const { opportunity: x, contact } = data
  const answer = (accept: boolean) => run(() => api('connections/' + id + '/answer', { accept }), accept ? 'Conexão aceita' : 'Oportunidade recusada')
  return (
    <div className="trip">
      <header className="trip-head">
        <div>
          <span className={'tag t' + x.status}>{matchState(x)}</span>
          <h1 title={x.from + ' → ' + x.to}>{city(x.from)} → {city(x.to)}</h1>
          <p>
            <span>{x.supplier ? 'Carga de ' : 'Transporte por '}{x.company}</span>
            <span>{categories[x.category]}, {amount(x.kg, x.cubicMeters)}</span>
          </p>
        </div>
        <a className="button" href="#/conexoes">Todas as oportunidades</a>
      </header>
      <div className="match">
        <div className="match-info">
          <div className={'sign l' + x.level}>
            <div className="sign-top"><span>Risco para esta carga</span></div>
            <div className="sign-time"><strong>{levelName(x.level)}</strong></div>
            <div className="sign-foot">
              <span>Índice {digits(x.riskIndex, 0)}</span>
              <span>Compatibilidade {digits(x.score, 0)} de 100</span>
            </div>
          </div>
          {contact ? (
            <section className="contact">
              <h2>Contato em {contact.company}</h2>
              <strong>{contact.name}</strong>
              <a href={'mailto:' + contact.email}><Mail aria-hidden="true" /> {contact.email}</a>
              {contact.phone ? <a href={'tel:' + contact.phone}><Phone aria-hidden="true" /> {contact.phone}</a> : <small>Telefone não informado.</small>}
              <small>Preço, pagamento e documentos são combinados diretamente entre as empresas.</small>
            </section>
          ) : (
            <div className="panel-actions">
              {x.status === 0 && (
                <>
                  <button className="primary" disabled={busy} onClick={() => run(() => api('connections/' + id + '/interest', {}), 'Interesse enviado')}>
                    Tenho interesse
                  </button>
                  <small>A outra empresa é avisada. Nome, e-mail e telefone só aparecem para as duas se ela aceitar.</small>
                </>
              )}
              {x.status === 1 && (x.interested ? <p>Interesse enviado. Você recebe um aviso quando {x.company} responder.</p> : (
                <>
                  <button className="primary" disabled={busy} onClick={() => answer(true)}><Check /> Aceitar e trocar contatos</button>
                  <button disabled={busy} onClick={() => answer(false)}><X /> Recusar</button>
                </>
              ))}
              {x.status === 3 && <p>Esta oportunidade foi recusada.</p>}
              {x.status === 4 && <p>A data da coleta já passou.</p>}
              {x.status === 5 && <p>Uma das empresas encerrou ou alterou a publicação, e ela não combina mais.</p>}
              {x.status === 6 && <p>A viagem foi cancelada.</p>}
              {failure && <Alert>{failure}</Alert>}
            </div>
          )}
          <dl className="facts">
            <div><dt>Coleta prevista</dt><dd>{moment(x.pickupAt)}</dd></div>
            <div><dt>Prazo da coleta</dt><dd>{moment(x.pickupFrom)} a {moment(x.pickupUntil)}</dd></div>
            <div><dt>Rota do caminhão</dt><dd>{city(x.routeFrom)} → {city(x.routeTo)}</dd></div>
            <div><dt>Saída e chegada</dt><dd>{moment(x.departure)} a {moment(x.arrival)}</dd></div>
            <div><dt>Desvio estimado</dt><dd>{detour(x.detourKm)}</dd></div>
            <div><dt>Uso do espaço livre</dt><dd>{digits(x.utilization, 0)}%</dd></div>
            <div><dt>Veículo</dt><dd>{x.vehicle}, carroceria {bodies[x.body].toLowerCase()}{x.refrigerated ? ', refrigerado' : ''}</dd></div>
            {x.checked && <div><dt>Previsão do tempo</dt><dd>{moment(x.checked)}</dd></div>}
          </dl>
          <small>O desvio é medido em linha reta, da rota até os pontos de coleta e entrega, ida e volta.</small>
        </div>
        <div className="match-map"><ConnectionMap path={data.path} pickup={data.pickup} delivery={data.delivery} /></div>
      </div>
    </div>
  )
}
