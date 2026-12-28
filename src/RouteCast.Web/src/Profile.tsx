import { LogOut } from 'lucide-react'
import { api } from './api'
import { useApp, useLoad } from './context'
import type { Session } from './context'
import { day } from './format'
import { current, disable, enable, needsInstall, supported } from './push'
import type { Devices } from './push'
import { useSave } from './save'
import { Alert, Failure, Field, Loading, PageHead } from './ui'

type Person = { name: string; email: string; phone: string | null; company: string }
type Renewed = { accessToken: string } & Omit<Session, 'token'>
const session = (r: Renewed): Session => ({ token: r.accessToken, role: r.role, name: r.name, company: r.company })

export function Profile() {
  const { session: me, enter, logout, notify } = useApp()
  const { data, error, reload } = useLoad(() => api<Person>('profile'), 'profile')
  const person = useSave(notify)
  const secret = useSave(notify)
  if (!data) return error ? <Failure error={error} retry={reload} /> : <Loading />
  const boss = me.role === 'Manager'
  return (
    <>
      <PageHead title="Meu perfil" sub={data.company + ', ' + (boss ? 'gestor' : 'motorista')}>
        <button onClick={logout}><LogOut /> Sair da conta</button>
      </PageHead>
      <div className="columns">
        <Notifications boss={boss} />
        <section>
          <h2>Meus dados</h2>
          <form
            onSubmit={(e) => {
              e.preventDefault()
              const f = new FormData(e.currentTarget)
              void person.run(async () => enter(session(await api<Renewed>('profile', { name: f.get('name'), phone: f.get('phone') }, 'PUT'))), 'Dados salvos')
            }}
          >
            <Field label="Nome"><input name="name" required maxLength={100} autoComplete="name" defaultValue={data.name} /></Field>
            <Field label="Telefone (opcional)" hint={boss ? undefined : 'O gestor usa para falar com você durante a viagem.'}>
              <input type="tel" name="phone" autoComplete="tel" maxLength={20} pattern="[+]?[0-9 .()\-]{8,20}" title="Informe DDD e número" defaultValue={data.phone ?? ''} />
            </Field>
            <Field label="E-mail" hint="É o seu login e não pode ser alterado aqui."><input type="email" value={data.email} readOnly /></Field>
            {person.error && <Alert>{person.error}</Alert>}
            <button className="primary" disabled={person.busy}>Salvar dados</button>
          </form>
        </section>
        <section>
          <h2>Trocar senha</h2>
          <form
            onSubmit={(e) => {
              e.preventDefault()
              const form = e.currentTarget, f = new FormData(form)
              void secret.run(async () => {
                enter(session(await api<Renewed>('profile/password', { current: f.get('current'), password: f.get('password') })))
                form.reset()
              }, 'Senha alterada. Outros aparelhos precisam entrar de novo.')
            }}
          >
            <input type="email" name="username" autoComplete="username" value={data.email} readOnly hidden />
            <Field label="Senha atual"><input type="password" name="current" required autoComplete="current-password" /></Field>
            <Field label="Nova senha" hint="Pelo menos 15 caracteres. Uma frase funciona bem.">
              <input type="password" name="password" required minLength={15} maxLength={256} autoComplete="new-password" />
            </Field>
            {secret.error && <Alert>{secret.error}</Alert>}
            <button className="primary" disabled={secret.busy}>Trocar senha</button>
          </form>
        </section>
        <section>
          <h2>Privacidade</h2>
          <p>{boss ? 'O RouteCast não acompanha a localização dos motoristas.' : 'O RouteCast não acompanha sua localização. A empresa vê apenas se você abriu o roteiro e os horários em que tocou em iniciar e em chegar.'}</p>
          <p className="links"><a href="#/privacidade">Política de privacidade</a> <a href="#/termos">Termos de uso</a></p>
        </section>
      </div>
    </>
  )
}

function Notifications({ boss }: { boss: boolean }) {
  const { notify } = useApp()
  const { data, error, reload } = useLoad(async () => {
    const [list, here] = await Promise.all([api<Devices>('push'), current().catch(() => null)])
    return { ...list, here: list.devices.find((d) => d.endpoint === here?.endpoint) }
  }, 'devices')
  const { busy, run, error: problem } = useSave((text) => {
    notify(text)
    reload()
  })
  const others = data?.devices.filter((d) => d !== data.here) ?? []
  return (
    <section data-testid="notifications">
      <h2>Notificações neste aparelho</h2>
      <p>{boss ? 'Receba na tela do aparelho os alertas das viagens e as novidades das conexões.' : 'Receba na tela do celular os roteiros novos, as mudanças de horário e os trechos de risco, mesmo com o RouteCast fechado.'} Sem isso, os avisos chegam por e-mail.</p>
      <Failure error={error} retry={reload} />
      {data && (!data.key ? <p className="hint">As notificações ainda não estão disponíveis neste ambiente.</p>
        : needsInstall ? (
          <ol className="steps">
            <li>No Safari, toque em Compartilhar.</li>
            <li>Escolha Adicionar à Tela de Início.</li>
            <li>Abra o RouteCast pelo novo ícone e volte a esta página.</li>
          </ol>
        ) : !supported ? <p className="hint">Este navegador não recebe notificações. Use o Chrome, o Edge ou o Firefox atualizado.</p>
          : data.here ? (
            <>
              <p className="on">Ativadas</p>
              <div className="actions">
                <button disabled={busy} onClick={() => run(() => api('push/test', {}), 'Notificação de teste enviada')}>Enviar teste</button>
                <button className="text danger" disabled={busy} onClick={() => run(disable, 'Notificações desativadas')}>Desativar</button>
              </div>
            </>
          ) : <button className="primary" disabled={busy} onClick={() => run(() => enable(data.key!), 'Notificações ativadas')}>Ativar notificações</button>)}
      {problem && <Alert>{problem}</Alert>}
      {others.length > 0 && (
        <>
          <h3>Outros aparelhos</h3>
          <ul className="devices">
            {others.map((d) => (
              <li key={d.id}>
                <span>{d.label}<small>desde {day(d.created)}</small></span>
                <button className="text" disabled={busy} onClick={() => run(() => api('push/remove', { endpoint: d.endpoint }), 'Aparelho removido')}>Remover</button>
              </li>
            ))}
          </ul>
        </>
      )}
    </section>
  )
}
