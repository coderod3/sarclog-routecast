import { useState } from 'react'
import type { FormEvent } from 'react'
import { Plus, Truck } from 'lucide-react'
import { api, ApiError } from './api'
import { useApp, useLoad } from './context'
import { bodies, categories, digits, moment, plans } from './format'
import { useSave } from './save'
import { Alert, Dialog, Empty, Failure, Field, Loading, PageHead, Segmented } from './ui'

type Vehicle = {
  id: string; plate: string; category: string; body: number; heightCm: number; averageSpeedKph: number; capacityKg: number
  capacityCubicMeters: number; refrigerated: boolean; active: boolean; widthCm: number | null; lengthCm: number | null
  tareKg: number | null; grossKg: number | null; high: boolean | null; units: number
}
type Profile = {
  rainSensitivity: number; temperatureSensitivity: number; vibrationSensitivity: number
  upperTemperatureLimitCelsius: number | null; lowerTemperatureLimitCelsius: number | null
}
type Cargo = { id: string; name: string; category: number; profile: Profile }
type User = { userId: string; name: string; phone: string | null; role: number; active: boolean; confirmed: boolean }

export function Vehicles() {
  const { reload: reloadCatalog, notify } = useApp()
  const { data, error, reload } = useLoad(() => api<Vehicle[]>('vehicles'), 'vehicles')
  const [editing, edit] = useState<Vehicle | 'new' | null>(null)
  const done = (text: string) => {
    edit(null)
    notify(text)
    reload()
    void reloadCatalog()
  }
  const list = data?.filter((v) => v.active)
  return (
    <>
      <PageHead title="Veículos" sub="Medidas e pesos definem por onde o caminhão pode passar.">
        <button className="primary" onClick={() => edit('new')}><Plus /> Novo veículo</button>
      </PageHead>
      <Failure error={error} retry={reload} />
      {!list ? !error && <Loading /> : !list.length ? (
        <Empty title="Nenhum veículo"><p>Cadastre o primeiro para planejar uma viagem.</p></Empty>
      ) : (
        <ul className="cards">
          {list.map((v) => (
            <li key={v.id}>
              <button onClick={() => edit(v)}>
                <Truck aria-hidden="true" />
                <span className="plate">{v.plate}</span>
                <strong>{v.category}</strong>
                {v.units > 1 && <span className="units">{v.units} unidades</span>}
                <span>{bodies[v.body]}{v.refrigerated && ', refrigerado'}</span>
                <span>{digits(v.capacityKg)} kg, {digits(v.capacityCubicMeters)} m³</span>
                {!v.tareKg && <em>Completar medidas</em>}
              </button>
            </li>
          ))}
        </ul>
      )}
      {editing && <VehicleForm vehicle={editing === 'new' ? null : editing} close={() => edit(null)} done={done} />}
    </>
  )
}

function VehicleForm({ vehicle: v, close, done }: { vehicle: Vehicle | null; close: () => void; done: (m: string) => void }) {
  const { error, busy, run } = useSave(done)
  const [linked, link] = useState<{ count: number; confirmation: string } | null>(null)
  function save(e: FormEvent<HTMLFormElement>) {
    e.preventDefault()
    const f = new FormData(e.currentTarget)
    const n = (name: string) => Number(f.get(name))
    void run(async () => {
      if (n('grossKg') < n('tareKg') + n('capacityKg'))
        throw new Error('O peso bruto precisa comportar a tara mais a capacidade de carga.')
      const { id } = await api<{ id: string }>('vehicles' + (v ? '/' + v.id : ''), {
        plate: f.get('plate'), category: f.get('category'), body: n('body'), heightCm: Math.round(n('height') * 100),
        averageSpeedKph: n('averageSpeedKph'), capacityKg: n('capacityKg'), capacityCubicMeters: n('capacityCubicMeters'),
        refrigerated: f.has('refrigerated'), units: n('units'),
      }, v ? 'PUT' : 'POST')
      await api('product/vehicles/' + id, {
        widthCm: Math.round(n('width') * 100), lengthCm: Math.round(n('length') * 100), heightCm: Math.round(n('height') * 100),
        tareKg: n('tareKg'), grossKg: n('grossKg'), high: f.has('high'),
      }, 'PUT')
    }, 'Veículo salvo')
  }
  const deactivate = (confirmation?: string) =>
    run(async () => {
      try {
        await api('vehicles/' + v!.id + (confirmation ? '?confirmation=' + confirmation : ''), undefined, 'DELETE')
      } catch (e) {
        const data = e instanceof ApiError ? e.data : null
        if (!data?.confirmation) throw e
        link({ count: (data.scheduled as unknown[]).length, confirmation: String(data.confirmation) })
        throw new Error('Este veículo tem viagens programadas.', { cause: e })
      }
    }, 'Veículo inativado')
  const meters = (cm?: number | null) => (cm ? cm / 100 : '')
  const number = (name: string, label: string, value: number | string | null | undefined, step = '1') => (
    <Field label={label}><input type="number" name={name} required min={step} step={step} defaultValue={value ?? ''} /></Field>
  )
  return (
    <Dialog title={v ? 'Veículo ' + v.plate : 'Novo veículo'} close={close}>
      <form onSubmit={save}>
        <div className="pair">
          <Field label="Placa" hint="Com várias unidades, a de uma delas."><input name="plate" required maxLength={8} pattern="[A-Za-z]{3}-?[0-9][A-Za-z0-9][0-9]{2}" title="Use o formato ABC1D23 ou ABC-1234" defaultValue={v?.plate} /></Field>
          <Field label="Unidades" hint="Quantos veículos iguais a este a empresa tem."><input type="number" name="units" required min="1" max="500" defaultValue={v?.units ?? 1} /></Field>
          <Field label="Categoria"><input name="category" required maxLength={80} placeholder="Truck, carreta, VUC" defaultValue={v?.category} /></Field>
          <Field label="Carroceria">
            <select name="body" defaultValue={v?.body ?? 0}>{bodies.map((x, i) => <option key={x} value={i}>{x}</option>)}</select>
          </Field>
          {number('averageSpeedKph', 'Velocidade média (km/h)', v?.averageSpeedKph ?? 65)}
          {number('height', 'Altura (m)', meters(v?.heightCm), '0.01')}
          {number('width', 'Largura (m)', meters(v?.widthCm), '0.01')}
          {number('length', 'Comprimento (m)', meters(v?.lengthCm), '0.01')}
          {number('capacityCubicMeters', 'Volume (m³)', v?.capacityCubicMeters, '0.1')}
          {number('capacityKg', 'Capacidade (kg)', v?.capacityKg)}
          {number('tareKg', 'Tara (kg)', v?.tareKg)}
          {number('grossKg', 'Peso bruto total (kg)', v?.grossKg)}
        </div>
        <div className="checks">
          <label><input type="checkbox" name="high" defaultChecked={v?.high ?? false} /> Veículo alto, mais sensível ao vento</label>
          <label><input type="checkbox" name="refrigerated" defaultChecked={v?.refrigerated} /> Refrigerado</label>
        </div>
        {error && <Alert>{error}</Alert>}
        <div className="actions">
          <button className="primary" disabled={busy}>Salvar</button>
          {v && !linked && <button type="button" className="text danger" disabled={busy} onClick={() => deactivate()}>Inativar</button>}
          {linked && (
            <button type="button" className="text danger" disabled={busy} onClick={() => deactivate(linked.confirmation)}>
              Inativar mesmo com {linked.count} {linked.count === 1 ? 'viagem programada' : 'viagens programadas'}
            </button>
          )}
        </div>
      </form>
    </Dialog>
  )
}

const scale: [number, string][] = [[0, 'Baixa'], [1, 'Média'], [2, 'Alta']]

export function CargoTypes() {
  const { reload: reloadCatalog, notify } = useApp()
  const { data, error, reload } = useLoad(() => Promise.all([
    api<Cargo[]>('cargo'), api<{ category: number; profile: Profile }[]>('cargo/defaults'),
  ]), 'cargo')
  const [editing, edit] = useState<Cargo | 'new' | null>(null)
  const list = data?.[0]
  return (
    <>
      <PageHead title="Cargas" sub="A sensibilidade de cada carga muda o risco do mesmo clima.">
        <button className="primary" disabled={!data} onClick={() => edit('new')}><Plus /> Novo tipo</button>
      </PageHead>
      <Failure error={error} retry={reload} />
      {!list ? !error && <Loading /> : !list.length ? <Empty title="Nenhum tipo de carga"><p>Cadastre o que você transporta.</p></Empty> : (
        <div className="scroll">
          <table className="data clickable">
            <thead><tr>{['Carga', 'Chuva', 'Temperatura', 'Vibração', 'Limites'].map((x) => <th key={x}>{x}</th>)}</tr></thead>
            <tbody>
              {list.map((x) => (
                <tr key={x.id} onClick={() => edit(x)}>
                  <td><button className="link" onClick={() => edit(x)}>{x.name}</button><small>{categories[x.category]}</small></td>
                  {[x.profile.rainSensitivity, x.profile.temperatureSensitivity, x.profile.vibrationSensitivity].map((n, i) => (
                    <td key={i}><span className="meter" aria-hidden="true">{[0, 1, 2].map((k) => <i key={k} data-on={k <= n} />)}</span> {scale[n][1]}</td>
                  ))}
                  <td>{limits(x.profile)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {editing && data && (
        <CargoForm
          cargo={editing === 'new' ? null : editing}
          defaults={data[1]}
          close={() => edit(null)}
          done={(text) => {
            edit(null)
            notify(text)
            reload()
            void reloadCatalog()
          }}
        />
      )}
    </>
  )
}
const limits = (p: Profile) =>
  [p.lowerTemperatureLimitCelsius != null && 'de ' + digits(p.lowerTemperatureLimitCelsius) + ' °C',
    p.upperTemperatureLimitCelsius != null && 'até ' + digits(p.upperTemperatureLimitCelsius) + ' °C'].filter(Boolean).join(' ') || 'Sem limite'

function CargoForm({ cargo, defaults, close, done }: {
  cargo: Cargo | null
  defaults: { category: number; profile: Profile }[]
  close: () => void
  done: (m: string) => void
}) {
  const standard = (category: number) => defaults.find((x) => x.category === category)!.profile
  const [name, setName] = useState(cargo?.name ?? '')
  const [category, setCategory] = useState(cargo?.category ?? 4)
  const [p, set] = useState<Profile>(cargo?.profile ?? standard(4))
  const { error, busy, run } = useSave(done)
  const limit = (field: 'lowerTemperatureLimitCelsius' | 'upperTemperatureLimitCelsius', label: string) => (
    <Field label={label}>
      <input type="number" step="0.5" value={p[field] ?? ''} onChange={(e) => set({ ...p, [field]: e.target.value === '' ? null : Number(e.target.value) })} />
    </Field>
  )
  return (
    <Dialog title={cargo ? cargo.name : 'Novo tipo de carga'} close={close}>
      <form
        onSubmit={(e) => {
          e.preventDefault()
          void run(async () => {
            const { lowerTemperatureLimitCelsius: low, upperTemperatureLimitCelsius: high } = p
            if (p.temperatureSensitivity > 0 && low == null && high == null) throw new Error('Informe ao menos um limite de temperatura.')
            if (low != null && high != null && low >= high) throw new Error('A mínima precisa ser menor que a máxima.')
            await api('cargo' + (cargo ? '/' + cargo.id : ''), { name, category, profile: p }, cargo ? 'PUT' : 'POST')
          }, 'Carga salva')
        }}
      >
        <div className="pair">
          <Field label="Nome"><input required maxLength={100} value={name} onChange={(e) => setName(e.target.value)} /></Field>
          <Field label="Categoria">
            <select value={category} onChange={(e) => { const n = Number(e.target.value); setCategory(n); set(standard(n)) }}>
              {categories.map((x, i) => <option key={x} value={i}>{x}</option>)}
            </select>
          </Field>
        </div>
        {([['rainSensitivity', 'Chuva'], ['temperatureSensitivity', 'Temperatura'], ['vibrationSensitivity', 'Vibração']] as const).map(([field, label]) => (
          <div className="sensitivity" key={field}>
            <span>{label}</span>
            <Segmented label={'Sensibilidade a ' + label.toLowerCase()} value={p[field]} options={scale} change={(n) => set({ ...p, [field]: n })} />
          </div>
        ))}
        <div className="pair">
          {limit('lowerTemperatureLimitCelsius', 'Mínima (°C)')}
          {limit('upperTemperatureLimitCelsius', 'Máxima (°C)')}
        </div>
        {error && <Alert>{error}</Alert>}
        <div className="actions">
          <button className="primary" disabled={busy}>Salvar</button>
          <button type="button" className="text" onClick={() => set(standard(category))}>Usar padrão da categoria</button>
        </div>
      </form>
    </Dialog>
  )
}

const manager = 10, driver = 11
const roles: Record<number, string> = { [manager]: 'Gestor', [driver]: 'Motorista' }

export function Team() {
  const { reload: reloadCatalog, notify } = useApp()
  const { data, error, reload } = useLoad(() => api<User[]>('users'), 'users')
  const [inviting, invite] = useState(false)
  const done = (text: string) => {
    invite(false)
    notify(text)
    reload()
    void reloadCatalog()
  }
  const change = useSave(done)
  const send = useSave(done)
  const edit = (u: User, role: number, active: boolean) =>
    change.run(async () => {
      try {
        await api('users/' + u.userId, { role, active }, 'PUT')
      } catch (e) {
        throw e instanceof ApiError && e.status === 409 ? new Error('A empresa precisa de ao menos um gestor ativo.', { cause: e }) : e
      }
    }, 'Acesso de ' + u.name + ' atualizado')
  return (
    <>
      <PageHead title="Equipe" sub="Quem acessa a empresa e com qual papel.">
        <button className="primary" onClick={() => invite(true)}><Plus /> Convidar</button>
      </PageHead>
      <Failure error={error} retry={reload} />
      {change.error && <Alert>{change.error}</Alert>}
      {!data ? !error && <Loading /> : (
        <ul className="people">
          {data.map((u) => (
            <li key={u.userId} data-off={!u.active}>
              <b aria-hidden="true">{u.confirmed ? u.name.charAt(0) : '?'}</b>
              <span><strong>{u.confirmed ? u.name : 'Convite enviado'}</strong><small>{!u.active ? 'Sem acesso' : u.confirmed ? 'Ativo' : 'Aguardando aceite'}{u.phone && <>, <a href={'tel:' + u.phone}>{u.phone}</a></>}</small></span>
              {u.confirmed ? (
                <>
                  <select aria-label={'Papel de ' + u.name} value={u.role} disabled={change.busy || !u.active} onChange={(e) => edit(u, Number(e.target.value), true)}>
                    {[manager, driver].map((r) => <option key={r} value={r}>{roles[r]}</option>)}
                  </select>
                  <button className="text" disabled={change.busy} onClick={() => edit(u, u.role, !u.active)}>{u.active ? 'Inativar' : 'Reativar'}</button>
                </>
              ) : <span>{roles[u.role]}</span>}
            </li>
          ))}
        </ul>
      )}
      {inviting && (
        <Dialog title="Convidar pessoa" close={() => invite(false)}>
          <form
            onSubmit={(e) => {
              e.preventDefault()
              const f = new FormData(e.currentTarget)
              void send.run(async () => {
                try {
                  await api('users/invite', { email: f.get('email'), role: Number(f.get('role')), phone: f.get('phone') || null })
                } catch (e) {
                  if (!(e instanceof ApiError)) throw e
                  throw e.status === 503 ? new Error('O envio de e-mail ainda não foi configurado neste ambiente.', { cause: e })
                    : e.status === 409 ? new Error('Este e-mail já tem conta.', { cause: e }) : e
                }
              }, 'Convite enviado')
            }}
          >
            <Field label="E-mail"><input type="email" name="email" required /></Field>
            <Field label="Papel">
              <select name="role" defaultValue={driver}>{[driver, manager].map((r) => <option key={r} value={r}>{roles[r]}</option>)}</select>
            </Field>
            <Field label="Telefone (opcional)"><input type="tel" name="phone" maxLength={20} pattern="[+]?[0-9 .()\-]{8,20}" title="Informe DDD e número" /></Field>
            {send.error && <Alert>{send.error}</Alert>}
            <button className="primary" disabled={send.busy}>Enviar convite</button>
          </form>
        </Dialog>
      )}
    </>
  )
}

export function Company() {
  const { catalog: c, reload, notify } = useApp()
  const { error, busy, run } = useSave((text) => {
    notify(text)
    void reload()
  })
  const contact = useSave((text) => {
    notify(text)
    void reload()
  })
  const warning = useSave((text) => {
    notify(text)
    void reload()
  })
  const plan = plans[c.plan]
  const calls = c.calls as typeof c.calls & { weatherLimit: number; resetUtc: string }
  return (
    <>
      <PageHead title={c.company} />
      <div className="columns">
        <section>
          <h2>Regras de jornada</h2>
          <p>Valem para viagens com prazo de chegada. As já programadas não mudam.</p>
          <form
            onSubmit={(e) => {
              e.preventDefault()
              const f = new FormData(e.currentTarget)
              void run(() => api('product/journey', { dailyHours: Number(f.get('dailyHours')), meal: f.has('meal') }, 'PUT'), 'Regras salvas')
            }}
          >
            <Field label="Limite diário de condução e paradas" hint="A lei prevê 8 h, mais 2 h, ou 4 h por acordo coletivo.">
              <select name="dailyHours" defaultValue={c.dailyHours}>{[8, 9, 10, 11, 12].map((h) => <option key={h} value={h}>{h} horas</option>)}</select>
            </Field>
            <div className="checks"><label><input type="checkbox" name="meal" defaultChecked={c.meal} /> Incluir 1 hora de refeição para motorista empregado</label></div>
            {error && <Alert>{error}</Alert>}
            <button className="primary" disabled={busy}>Salvar regras</button>
          </form>
        </section>
        <section>
          <h2>Avisos ao motorista</h2>
          <p>Antes de cada trecho de risco alto ou crítico, o motorista recebe um aviso com a condição prevista e o que fazer.</p>
          <form
            onSubmit={(e) => {
              e.preventDefault()
              const leadMinutes = Number(new FormData(e.currentTarget).get('leadMinutes'))
              void warning.run(() => api('product/notices', { leadMinutes }, 'PUT'), 'Antecedência salva')
            }}
          >
            <Field label="Antecedência" hint="Vale também para os avisos já programados.">
              <select name="leadMinutes" defaultValue={c.leadMinutes}>
                {[10, 15, 20, 30, 45, 60, 90, 120, 180].map((m) => <option key={m} value={m}>{m < 60 ? m + ' minutos' : digits(m / 60) + (m === 60 ? ' hora' : ' horas')} antes</option>)}
              </select>
            </Field>
            {warning.error && <Alert>{warning.error}</Alert>}
            <button className="primary" disabled={warning.busy}>Salvar antecedência</button>
          </form>
        </section>
        <section>
          <h2>Contato para conexões</h2>
          <p>Só aparece para outra empresa depois que uma conexão é aceita.</p>
          <form
            onSubmit={(e) => {
              e.preventDefault()
              const phone = new FormData(e.currentTarget).get('phone')
              void contact.run(() => api('product/contact', { phone }, 'PUT'), 'Contato salvo')
            }}
          >
            <Field label="Telefone da empresa (opcional)">
              <input type="tel" name="phone" autoComplete="tel" maxLength={20} pattern="[+]?[0-9 .()\-]{8,20}" title="Informe DDD e número" defaultValue={c.phone ?? ''} />
            </Field>
            {contact.error && <Alert>{contact.error}</Alert>}
            <button className="primary" disabled={contact.busy}>Salvar contato</button>
          </form>
        </section>
        <section>
          <h2>Plano {plan?.name ?? c.plan}</h2>
          <p className="big"><strong>{c.used}</strong> de {plan?.routes ?? '—'} rotas no mês</p>
          <progress max={plan?.routes ?? 1} value={c.used} aria-label="Rotas usadas no mês" />
          <a className="button" href="#/assinatura">Ver plano e assinatura</a>
          <h3>Consultas de hoje</h3>
          <dl className="facts">
            <div><dt>Endereços</dt><dd>{digits(calls.search)}</dd></div>
            <div><dt>Rotas</dt><dd>{digits(calls.routing)}</dd></div>
            <div><dt>Previsões</dt><dd>{digits(calls.weather)}</dd></div>
          </dl>
          <p>O contador zera em {moment(calls.resetUtc)}.</p>
        </section>
      </div>
    </>
  )
}
