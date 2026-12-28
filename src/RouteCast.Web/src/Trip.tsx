import { useState } from 'react'
import { CalendarClock, CheckCircle2, Pencil, Send } from 'lucide-react'
import { api, analysis, ApiError, displayError } from './api'
import type { Option, Plan, Report, Route } from './api'
import { Analysis } from './Analysis'
import { go, useApp, useLoad } from './context'
import { city, digits, events, index, inputTime, levelName, message, moment, rawTime, stretch, time } from './format'
import { OfferChoices, TripOffers } from './TripOffers'
import { publish, spaces } from './board'
import type { Space } from './board'
import { Alert, Dialog, Empty, Failure, Field, Loading, Status } from './ui'

export function Trip({ id }: { id: string }) {
  const read = async (signal?: AbortSignal) => {
    const plan = await api<Plan>('plans/' + id, undefined, 'GET', signal)
    return { plan, report: plan.latest ? await api<Report>(analysis(id, plan.latest), undefined, 'GET', signal) : null }
  }
  const { data, error, reload, replace } = useLoad(read, 'trip-' + id)
  if (!data) return error ? <Failure error={error} retry={reload} /> : <Loading label="Abrindo a viagem" />
  const refresh = async (signal?: AbortSignal) => {
    await api('plans/' + id + '/refresh', { version: data.plan.version, key: crypto.randomUUID() }, 'POST', signal)
      .catch((e) => { if (!(e instanceof ApiError && e.status === 409)) throw e })
    const next = await read(signal)
    replace(next)
    return next.report!
  }
  return <TripPage plan={data.plan} report={data.report} reload={reload} refresh={refresh} />
}

function TripPage({ plan, report, reload, refresh }: {
  plan: Plan
  report: Report | null
  reload: () => void
  refresh: (signal?: AbortSignal) => Promise<Report>
}) {
  const { catalog: c, notify } = useApp()
  const d = plan.draft
  const vehicle = c.vehicles.find((v) => v.id === d.vehicleId)
  const driver = c.drivers.find((x) => x.id === d.driverId)
  const cargo = c.cargo.find((x) => x.id === d.cargoId)
  const [dialog, open] = useState<'move' | 'cancel' | null>(null)
  const [approving, approve] = useState<Option | null>(null)
  const [error, fail] = useState('')
  const [busy, wait] = useState(false)
  const scheduled = plan.status === 2 || plan.status === 3
  const analyzed = plan.status === 1
  const fresh = !!report && Date.parse(report.expiresUtc) > Date.now()

  async function act(path: string, body: unknown, done: string, offers: Space[] = []) {
    wait(true)
    fail('')
    try {
      await api('plans/' + plan.id + '/' + path, body)
      open(null)
      approve(null)
      await publish(plan.id, offers).then(() => notify(done), (e) => notify(done + ', mas a oferta não foi publicada: ' + displayError(e)))
      reload()
    } catch (e) {
      fail(displayError(e))
    } finally {
      wait(false)
    }
  }

  const panel = (option: Option, route: Route, completing: boolean, other?: { name: string; open: () => void }) => (
    <div className="panel-actions">
      {analyzed && c.plan === 'Free' && <p>O plano Gratuito analisa rotas, mas não programa viagens.</p>}
      {analyzed && c.plan !== 'Free' && option.feasible && (!fresh || !route.blocked) && (fresh ? (
        <>
          {option.clash && (
            <div className="warn" data-testid="clash">
              <strong>{option.clash.kind === 'DriverBusy' ? driver?.name + ' já tem viagem nesse horário.' : option.clash.units > 1 ? 'As ' + option.clash.units + ' unidades deste veículo já estão em uso.' : 'Este veículo já tem viagem nesse horário.'}</strong>
              <p>
                {city(option.clash.from)} → {city(option.clash.to)}, de {moment(option.clash.departure)} até {moment(option.clash.arrival)}. Escolha outro horário ou{' '}
                <a href={'#/planejar/' + plan.id}>{option.clash.kind === 'DriverBusy' ? 'troque o motorista' : 'troque o veículo'}</a>.
              </p>
              <a href={'#/viagem/' + option.clash.planId}>Ver a outra viagem</a>
            </div>
          )}
          <button className="primary" disabled={!option.approvable || !!option.clash} onClick={() => approve(option)}>
            <CheckCircle2 /> Programar esta saída
          </button>
          {!option.approvable && (
            completing ? <small>Liberado assim que os últimos pontos chegarem.</small> : (
              <div className="warn" data-testid="unavailable">
                <strong>Esta rota ainda não pode ser programada.</strong>
                <p>{gap(option, route)} {other ? 'A ' + other.name + ' está completa.' : 'Tente de novo mais tarde.'}</p>
                {other && <button onClick={other.open}>Ver a {other.name}</button>}
              </div>
            )
          )}
        </>
      ) : (
        <>
          <button
            className="primary"
            disabled={busy}
            onClick={() => {
              wait(true)
              fail('')
              refresh().catch((e) => fail(displayError(e))).finally(() => wait(false))
            }}
          >
            {busy ? 'Atualizando' : 'Atualizar previsão'}
          </button>
          <small>A previsão tem mais de 1 hora. Atualize antes de programar.</small>
        </>
      ))}
      {scheduled && (
        <>
          <button
            className={plan.shared ? '' : 'primary'}
            disabled={busy || plan.shared}
            onClick={() => act('share', { driverId: d.driverId, version: plan.version }, 'Roteiro enviado para ' + driver?.name)}
          >
            <Send /> {plan.shared ? 'Roteiro com ' + driver?.name : 'Enviar roteiro ao motorista'}
          </button>
          {plan.shared && (
            <small>
              {plan.opened ? 'Aberto em ' + moment(plan.opened) : 'O motorista ainda não abriu'}
              {driver?.phone && <>. <a href={'tel:' + driver.phone}>Ligar para {driver.phone}</a></>}
            </small>
          )}
          <button onClick={() => open('move')}><CalendarClock /> Mudar horário</button>
        </>
      )}
      {plan.status <= 3 && <button className="text danger" onClick={() => open('cancel')}>Cancelar viagem</button>}
    </div>
  )

  return (
    <div className="trip">
      <header className="trip-head">
        <div>
          <Status value={plan.status} />
          <h1 title={d.origin?.label + ' → ' + d.destination?.label}>
            {[d.origin, ...(d.via ?? []), d.destination].map((p) => city(p?.label)).join(' → ')}
          </h1>
          <p>
            {[vehicle && vehicle.category + ' ' + vehicle.plate, cargo && cargo.name + ', ' + digits(d.loadKg) + ' kg', driver?.name,
              (d.withStops ? 'chegar até ' : 'sair às ') + moment(plan.target ?? d.target)].filter(Boolean).map((x) => <span key={x}>{x}</span>)}
          </p>
        </div>
        {plan.status < 2 && <a className="button" href={'#/planejar/' + plan.id}><Pencil /> Editar</a>}
      </header>
      {error && !dialog && !approving && <Alert>{error}</Alert>}
      {plan.status === 3 && (
        <Alert
          action={!plan.events?.some((e) => e.action === 'AlertAcknowledged') && (
            <button disabled={busy} onClick={() => act('acknowledge?version=' + plan.version, {}, 'Ciência registrada')}>Estou ciente</button>
          )}
        >
          <strong>Esta viagem pede atenção.</strong> {message(plan.alertReason)} Mude o horário ou confirme com o motorista.
        </Alert>
      )}
      {plan.stale && scheduled && <Alert>A última conferência não encontrou previsão completa. Vamos tentar de novo antes da saída.</Alert>}
      {report && report.routes.length > 0 ? (
        <Analysis plan={plan} report={report} live={analyzed && fresh} hold={!!approving || !!dialog || busy} refresh={refresh} panel={panel} />
      ) : plan.intent === 'AwaitForecast' ? (
        <Empty title="Ainda não há previsão para essa data">
          <p>A análise será feita a partir de {plan.due ? moment(plan.due) : 'quando houver dados'}. Você não precisa fazer nada.</p>
        </Empty>
      ) : (
        <Empty title="Esta viagem ainda não foi analisada">
          <p>{plan.failure ? 'A última tentativa não terminou. ' : ''}Revise os dados e peça a análise.</p>
          {plan.status < 2 && <button className="primary" onClick={() => go('planejar/' + plan.id)}>Continuar</button>}
        </Empty>
      )}
      {scheduled && <TripOffers plan={plan} vehicle={vehicle} />}
      {!!plan.events?.length && (
        <section className="log">
          <h2>Histórico da viagem</h2>
          <ol>
            {[...plan.events].reverse().map((e, i) => (
              <li key={i}><time>{moment(e.at)}</time><span>{events[e.action] ?? e.action}{e.criticalAccepted && ', com ciência do risco crítico'}</span></li>
            ))}
          </ol>
        </section>
      )}

      {approving && (
        <Dialog title="Programar viagem" close={() => approve(null)}>
          <form
            onSubmit={(e) => {
              e.preventDefault()
              void act('approve', { version: plan.version, optionId: approving.id, available: true, rested: true,
                acceptCritical: approving.level === 3 }, 'Viagem programada', spaces(new FormData(e.currentTarget)))
            }}
          >
            <p>
              Saída {moment(approving.departure)}, chegada {moment(approving.arrival)}. Risco{' '}
              {levelName(approving.level).toLowerCase()}, índice {index(approving)}.
            </p>
            <p>A previsão será conferida até a saída e você recebe um aviso se o risco subir.</p>
            <Checks driver={driver?.name} critical={approving.level === 3} />
            {vehicle && <OfferChoices plan={plan} vehicle={vehicle} />}
            {error && <Alert>{error}</Alert>}
            <button className="primary" disabled={busy}>Programar para {time(approving.departure)}</button>
          </form>
        </Dialog>
      )}
      {dialog === 'move' && (
        <Dialog title="Mudar horário" close={() => open(null)}>
          <form
            onSubmit={(e) => {
              e.preventDefault()
              const data = new FormData(e.currentTarget)
              void act('reschedule', { key: crypto.randomUUID(), version: plan.version, target: rawTime(String(data.get('target'))),
                available: true, rested: true, acceptCritical: data.has('critical') }, 'Horário alterado')
            }}
          >
            <Field label={d.withStops ? 'Nova chegada' : 'Nova saída'} hint="O trajeto continua o mesmo. O risco é recalculado para o novo horário.">
              <input type="datetime-local" name="target" required defaultValue={inputTime(Date.parse(plan.target ?? d.target))} />
            </Field>
            <Checks driver={driver?.name} critical optional />
            {error && <Alert>{error}</Alert>}
            <button className="primary" disabled={busy}>{busy ? 'Recalculando' : 'Confirmar novo horário'}</button>
          </form>
        </Dialog>
      )}
      {dialog === 'cancel' && (
        <Dialog title="Cancelar viagem" close={() => open(null)}>
          <p>A viagem sai da programação{plan.shared && ' e o motorista perde o acesso ao roteiro'}. Não é possível desfazer.</p>
          {error && <Alert>{error}</Alert>}
          <button className="primary" disabled={busy} onClick={() => act('cancel?version=' + plan.version, {}, 'Viagem cancelada')}>
            Cancelar viagem
          </button>
        </Dialog>
      )}
    </div>
  )
}

function gap(o: Option, route: Route) {
  const missing = o.missing ?? []
  if (missing.includes('pavimentação'))
    return 'Os provedores não informaram o pavimento de ' + stretch(route.meters * (1 - (o.roadPercent ?? 0) / 100)) + ' do caminho.'
  if (missing.includes('classificação viária')) return 'Não foi possível confirmar o tipo de via de um trecho.'
  const weather = missing.filter((x) => x !== 'avisos oficiais')
  return 'Falta a previsão' + (weather.length ? ' de ' + weather.join(', ') : '') + ' em parte do caminho.'
}

function Checks({ driver, critical, optional }: { driver?: string; critical: boolean; optional?: boolean }) {
  return (
    <div className="checks">
      <label><input type="checkbox" required /> {driver ?? 'O motorista'} está disponível</label>
      <label><input type="checkbox" required /> O descanso anterior foi cumprido</label>
      {critical && (
        <label>
          <input type="checkbox" name="critical" required={!optional} />
          {optional ? 'Aceito se o risco for crítico' : 'Estou ciente do risco crítico'}
        </label>
      )}
    </div>
  )
}
