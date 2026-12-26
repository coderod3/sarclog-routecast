import { useState } from 'react'
import type { FormEvent, ReactNode } from 'react'
import { ArrowRight } from 'lucide-react'
import { api, ApiError, displayError } from './api'
import type { Session } from './context'
import { Poster } from './Poster'
import { Alert, Field, Logo, Segmented } from './ui'

type Page = 'login' | 'signup' | 'recover' | 'reset' | 'confirm' | 'invite'
function linked(): { page: Page; token: string } {
  const token = new URLSearchParams(location.hash.slice(1)).get('token') ?? ''
  const name = location.pathname.split('/').at(-1)
  const page = name === 'reset' || name === 'confirm' ? name : name === 'invite' || name === 'route-invite' ? 'invite' : 'login'
  return token ? { page, token } : { page: 'login', token }
}
const password = (
  <Field label="Senha" hint="Pelo menos 15 caracteres. Uma frase funciona bem.">
    <input type="password" name="password" required minLength={15} maxLength={256} autoComplete="new-password" />
  </Field>
)
const terms = (
  <div className="checks">
    <label><input type="checkbox" required /> <span>Aceito os <a href="#/termos" target="_blank">termos de uso</a></span></label>
    <label><input type="checkbox" required /> <span>Aceito a <a href="#/privacidade" target="_blank">política de privacidade</a></span></label>
  </div>
)

export function Access({ enter, notice }: { enter: (s: Session) => void; notice: string }) {
  const [start] = useState(linked)
  const [page, set] = useState<Page>(start.page)
  const [kind, setKind] = useState(0)
  const [error, fail] = useState('')
  const [info, tell] = useState('')
  const [busy, wait] = useState(false)
  const show = (next: Page, text = '') => {
    if (start.token) history.replaceState(null, '', import.meta.env.BASE_URL)
    set(next)
    fail('')
    tell(text)
  }
  const submit = (work: (f: Record<string, string>) => Promise<void>) => async (e: FormEvent<HTMLFormElement>) => {
    e.preventDefault()
    const data = Object.fromEntries(new FormData(e.currentTarget)) as Record<string, string>
    wait(true)
    fail('')
    try {
      await work(data)
    } catch (e) {
      fail(e instanceof ApiError && e.status === 503 ? 'O envio de e-mail ainda não foi configurado neste ambiente.' : displayError(e))
    } finally {
      wait(false)
    }
  }
  const send = (text: string) => <button className="primary" disabled={busy}>{text} <ArrowRight /></button>
  const back = <button type="button" className="link" onClick={() => show('login')}>Voltar para entrar</button>
  const screens: Record<Page, [string, ReactNode]> = {
    login: ['Entrar', (
      <form onSubmit={submit(async (f) => {
        const r = await api<{ accessToken: string } & Omit<Session, 'token'>>('accounts/login', f)
        enter({ token: r.accessToken, role: r.role, name: r.name, company: r.company })
      })}>
        <Field label="E-mail"><input type="email" name="email" required autoComplete="username" /></Field>
        <Field label="Senha"><input type="password" name="password" required autoComplete="current-password" /></Field>
        {(error || notice) && <Alert>{error || notice}</Alert>}
        {send('Entrar')}
        <p className="access-links">
          <button type="button" className="link" onClick={() => show('recover')}>Esqueci minha senha</button>
          <button type="button" className="link" onClick={() => show('signup')}>Criar conta</button>
        </p>
      </form>
    )],
    signup: ['Criar conta', (
      <form onSubmit={submit(async (f) => {
        await api('accounts/signup', { name: f.name, email: f.email, password: f.password, document: f.document, kind, acceptTerms: true, acceptPrivacy: true })
        show('login', 'Conta criada. Abra o link que enviamos para ' + f.email + '.')
      })}>
        <Segmented label="Tipo de conta" value={kind} options={[[0, 'Empresa'], [1, 'Produtor'], [2, 'Autônomo']]} change={setKind} />
        <Field label={kind === 0 ? 'Nome da empresa' : 'Nome'}><input name="name" required maxLength={100} autoComplete="organization" /></Field>
        <Field label={kind === 0 ? 'CNPJ' : kind === 1 ? 'CPF ou CNPJ' : 'CPF'}><input name="document" required maxLength={24} /></Field>
        <Field label="E-mail"><input type="email" name="email" required autoComplete="username" /></Field>
        {password}
        {terms}
        {error && <Alert>{error}</Alert>}
        {send('Criar conta')}
        {back}
      </form>
    )],
    recover: ['Recuperar senha', (
      <form onSubmit={submit(async (f) => {
        await api('accounts/recover', f).catch((e) => {
          if (!(e instanceof ApiError && e.status === 202)) throw e
        })
        show('login', 'Se o e-mail tiver conta, o link de redefinição chega em instantes.')
      })}>
        <Field label="E-mail da conta"><input type="email" name="email" required autoComplete="username" /></Field>
        {error && <Alert>{error}</Alert>}
        {send('Enviar link')}
        {back}
      </form>
    )],
    reset: ['Nova senha', (
      <form onSubmit={submit(async (f) => {
        await api('accounts/reset', { token: start.token, password: f.password }).catch(expired)
        show('login', 'Senha alterada. Entre com a nova senha.')
      })}>
        {password}
        {error && <Alert>{error}</Alert>}
        {send('Salvar senha')}
        <button type="button" className="link" onClick={() => show('recover')}>Pedir outro link</button>
      </form>
    )],
    confirm: ['Confirmar e-mail', (
      <form onSubmit={submit(async () => {
        await api('accounts/confirm', { token: start.token }).catch(expired)
        show('login', 'E-mail confirmado. Você já pode entrar.')
      })}>
        <p>Falta só confirmar seu e-mail.</p>
        {error && <Alert>{error}</Alert>}
        {send('Confirmar')}
        {back}
      </form>
    )],
    invite: ['Criar seu acesso', (
      <form onSubmit={submit(async (f) => {
        await api('accounts/accept', { token: start.token, name: f.name, password: f.password, acceptTerms: true, acceptPrivacy: true }).catch(expired)
        show('login', 'Acesso criado. Entre com seu e-mail e senha.')
      })}>
        <Field label="Seu nome"><input name="name" required maxLength={100} autoComplete="name" /></Field>
        {password}
        {terms}
        {error && <Alert>{error}</Alert>}
        {send('Criar acesso')}
      </form>
    )],
  }
  const [title, body] = screens[page]
  return (
    <main className="access">
      <section>
        <div className="wordmark"><Logo size={40} /> RouteCast</div>
        <div className="access-form" key={page}>
          <h1>{title}</h1>
          {info && <p role="status" className="info">{info}</p>}
          {body}
        </div>
        <p className="access-legal"><a href="#/termos" target="_blank">Termos de uso</a> <a href="#/privacidade" target="_blank">Privacidade</a></p>
      </section>
      <Poster />
    </main>
  )
}
function expired(e: unknown): never {
  throw e instanceof ApiError && e.status === 400 ? new Error('Este link expirou ou já foi usado.', { cause: e }) : e
}
