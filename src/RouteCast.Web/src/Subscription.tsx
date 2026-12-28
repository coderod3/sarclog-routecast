import { useEffect, useRef, useState } from 'react'
import { Check, ExternalLink } from 'lucide-react'
import { api, displayError } from './api'
import { go, useApp, useLoad } from './context'
import { day, longDay, money, plans as names } from './format'
import { useSave } from './save'
import { Alert, Dialog, Failure, Loading, PageHead } from './ui'

type Terms = { code: string; name: string; monthlyCents: number; routes: number; excessCents: number | null; schedules: boolean; connections: number | null }
type State = {
  plan: string; planEnds: string | null; paymentFailed: boolean; subscribed: boolean; available: boolean; test: boolean; used: number; excess: number
  plans: Terms[]
  charges: { id: string; plan: string; amountCents: number; paid: boolean; at: string; from: string; until: string; receipt: string | null }[]
}

const features = (p: Terms) => [
  p.routes + ' rotas analisadas por mês',
  p.excessCents ? money(p.excessCents) + ' por rota além das ' + p.routes : 'Sem cobrança além do valor do plano',
  p.schedules ? 'Programação, avisos e roteiro para o motorista' : 'Só análise, sem programar viagens',
  p.connections ? p.connections + ' conexão com outra empresa por mês' : 'Conexões sem limite',
]

export function Subscription({ session }: { session?: string }) {
  const { notify, reload: reloadCatalog } = useApp()
  const { data, error, reload } = useLoad(() => api<State>('subscription'), 'subscription')
  const [chosen, choose] = useState<Terms | null>(null)
  const [failure, fail] = useState('')
  const confirmed = useRef('')
  const { busy, run, error: problem } = useSave((text) => {
    choose(null)
    if (text) notify(text)
    reload()
    void reloadCatalog()
  })
  useEffect(() => {
    if (!session || confirmed.current === session) return
    confirmed.current = session
    api('subscription/confirm', { session })
      .then(() => notify('Pagamento confirmado. Seu plano já está ativo.'), (e) => fail('Ainda não recebemos a confirmação do pagamento. ' + displayError(e)))
      .finally(() => {
        go('assinatura')
        reload()
        void reloadCatalog()
      })
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [session])
  if (!data) return error ? <Failure error={error} retry={reload} /> : <Loading />
  if (session) return <Loading label="Confirmando o pagamento" />
  const now = data.plans.find((p) => p.code === data.plan)!
  const visit = async (path: string, body: unknown) => {
    const { url } = await api<{ url: string | null }>(path, body)
    if (url) location.href = url
    return url
  }
  const change = (p: Terms) => run(() => visit('subscription', { plan: p.code }), data.subscribed || !p.monthlyCents ? 'Plano atualizado' : '')
  const extra = data.excess * (now.excessCents ?? 0)
  const left = Math.max(0, now.routes - data.used)
  return (
    <>
      <PageHead title="Plano e assinatura" sub={data.test && data.available ? 'Pagamento em modo de teste. Nenhum valor é cobrado.' : undefined}>
        {data.subscribed && <button disabled={busy} onClick={() => run(() => visit('subscription/portal', {}), '')}>Forma de pagamento <ExternalLink /></button>}
      </PageHead>
      {failure && <Alert>{failure}</Alert>}
      {problem && !chosen && <Alert>{problem}</Alert>}
      {data.paymentFailed && <Alert><strong>O último pagamento não foi aprovado.</strong> Atualize a forma de pagamento para manter o plano.</Alert>}
      {data.planEnds && (
        <Alert action={<button disabled={busy} onClick={() => change(now)}>Manter o {now.name}</button>}>
          O plano {now.name} vale até {longDay(data.planEnds)}. Depois disso, sua empresa volta ao Gratuito.
        </Alert>
      )}
      <section className="usage">
        <div>
          <h2>{now.name}</h2>
          <p className="big"><strong>{data.used}</strong> de {now.routes} rotas no mês</p>
        </div>
        <progress max={now.routes} value={Math.min(data.used, now.routes)} aria-label="Rotas usadas no mês" />
        <p>
          {data.excess > 0 ? data.excess + (data.excess === 1 ? ' rota excedente' : ' rotas excedentes') + ' neste mês, ' + money(extra) + '.'
            : left ? (left === 1 ? 'Resta 1 rota' : 'Restam ' + left + ' rotas') + ' até o fim do mês.'
              : now.excessCents ? 'A próxima rota custa ' + money(now.excessCents) + '.' : 'As rotas do mês acabaram. Mude de plano para continuar analisando.'}
        </p>
      </section>
      <ul className="plans">
        {data.plans.map((p) => {
          const mine = p.code === data.plan
          return (
            <li key={p.code} data-current={mine}>
              <h2>{p.name}</h2>
              <p className="price">{p.monthlyCents ? <><strong>{money(p.monthlyCents)}</strong> por mês</> : <strong>R$ 0</strong>}</p>
              <ul>{features(p).map((x) => <li key={x}><Check aria-hidden="true" />{x}</li>)}</ul>
              {mine ? <span className="mine">Plano atual</span> : (
                <button className={p.monthlyCents > now.monthlyCents ? 'primary' : ''} disabled={busy || (!data.available && (p.monthlyCents > 0 || data.subscribed)) || (!p.monthlyCents && !!data.planEnds)} onClick={() => choose(p)}>
                  {p.monthlyCents ? (data.subscribed ? 'Mudar para o ' : 'Assinar o ') + p.name : data.planEnds ? 'Mudança agendada' : 'Voltar ao Gratuito'}
                </button>
              )}
            </li>
          )
        })}
      </ul>
      {!data.available && <p className="hint">O pagamento ainda não está disponível. Os planos pagos poderão ser assinados aqui em breve.</p>}
      <section className="log">
        <h2>Cobranças</h2>
        {!data.charges.length ? <p>Nenhuma cobrança até agora.</p> : (
          <div className="scroll">
            <table className="data">
              <thead><tr>{['Data', 'Plano', 'Período', 'Valor', 'Situação', 'Recibo'].map((x) => <th key={x}>{x}</th>)}</tr></thead>
              <tbody>
                {data.charges.map((c) => (
                  <tr key={c.id}>
                    <td>{day(c.at)}</td><td>{names[c.plan]?.name ?? c.plan}</td><td>{day(c.from)} a {day(c.until)}</td><td>{money(c.amountCents)}</td>
                    <td>{c.paid ? 'Paga' : 'Não aprovada'}</td>
                    <td>{c.receipt ? <a href={c.receipt} target="_blank" rel="noopener noreferrer">Abrir</a> : '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
      {chosen && (
        <Dialog title={chosen.monthlyCents ? 'Mudar para o ' + chosen.name : 'Voltar ao Gratuito'} close={() => choose(null)}>
          <p>{explain(chosen, data)}</p>
          {problem && <Alert>{problem}</Alert>}
          <div className="actions">
            <button className="primary" disabled={busy} onClick={() => void change(chosen)}>
              {chosen.monthlyCents && !data.subscribed ? 'Ir para o pagamento' : 'Confirmar'}
            </button>
            <button onClick={() => choose(null)}>Agora não</button>
          </div>
        </Dialog>
      )}
    </>
  )
}

function explain(p: Terms, data: State) {
  if (!p.monthlyCents)
    return (data.subscribed ? 'O plano atual continua até o fim do período já pago. Depois, ' : 'A mudança vale na hora. ') +
      (data.subscribed ? 'sua' : 'Sua') + ' empresa passa a ter ' + p.routes + ' rotas por mês e não programa novas viagens. As já programadas continuam valendo.'
  if (data.subscribed) return 'A mudança vale na hora. A diferença proporcional entra na próxima cobrança, e o plano passa a custar ' + money(p.monthlyCents) + ' por mês.'
  return 'Você paga ' + money(p.monthlyCents) + ' por mês em uma página segura da Stripe. O RouteCast não recebe os dados do cartão. Dá para cancelar quando quiser.'
}
