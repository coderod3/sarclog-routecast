import { Component, useEffect, useId, useRef } from 'react'
import type { ReactNode } from 'react'
import { X } from 'lucide-react'
import { displayError } from './api'
import { levelName, states } from './format'

export function Logo({ size = 34 }: { size?: number }) {
  return (
    <svg width={size} height={size} viewBox="0 0 64 64" aria-hidden="true">
      <rect width="64" height="64" rx="15" fill="#3263de" />
      <path d="M20 58 27 30C29 20 35 16 46 12l5 7c-8 4-11 7-11 14l5 25Z" fill="#fff" />
      <path d="m32 56 .7-9M33 40l.8-7m1.700-5.500 4-5.500" stroke="#3263de" strokeWidth="3.200" strokeLinecap="round" fill="none" />
      <path d="m16 8 9 9-9 9-9-9Z" fill="#f0b429" />
    </svg>
  )
}

export function LevelMark({ level, size = 18 }: { level?: number | null; size?: number }) {
  const n = level ?? -1
  return (
    <svg className={'mark m' + n} width={size} height={size} viewBox="0 0 20 20" aria-hidden="true">
      {n === 0 && <circle cx="10" cy="10" r="8" />}
      {n === 1 && <path d="M10 1 19 10 10 19 1 10Z" />}
      {n === 2 && <path d="M10 1.500 19 18H1Z" />}
      {n === 3 && <path d="M6.300 1h7.400L19 6.300v7.400L13.700 19H6.300L1 13.700V6.300Z" />}
      {n < 0 && <circle cx="10" cy="10" r="7" />}
    </svg>
  )
}

export function Level({ level }: { level?: number | null }) {
  return (
    <span className="level">
      <LevelMark level={level} />
      {levelName(level)}
    </span>
  )
}

export function Status({ value }: { value: number }) {
  return <span className={'status s' + value}>{states[value]}</span>
}

export function Alert({ children, action }: { children: ReactNode; action?: ReactNode }) {
  return (
    <div className="alert" role="alert">
      <LevelMark level={1} size={22} />
      <div>{children}</div>
      {action}
    </div>
  )
}

export function Failure({ error, retry }: { error: unknown; retry?: () => void }) {
  if (!error) return null
  return (
    <Alert action={retry && <button onClick={retry}>Tentar de novo</button>}>{displayError(error)}</Alert>
  )
}

export function Loading({ label = 'Carregando' }: { label?: string }) {
  return (
    <div className="loading" role="status">
      <i />
      {label}
    </div>
  )
}

export function Empty({ title, children }: { title: string; children?: ReactNode }) {
  return (
    <div className="empty">
      <svg viewBox="0 0 220 60" width="220" aria-hidden="true">
        <path d="M0 50h220" />
        <path className="lane" d="M8 50h204" />
        <path className="post" d="M110 50V34" />
        <path className="sign-shape" d="m110 2 17 17-17 17-17-17Z" />
      </svg>
      <h2>{title}</h2>
      {children}
    </div>
  )
}

export class Boundary extends Component<{ children: ReactNode }, { failed: boolean }> {
  state = { failed: false }
  static getDerivedStateFromError = () => ({ failed: true })
  render() {
    if (!this.state.failed) return this.props.children
    return (
      <Empty title="Não foi possível abrir esta página">
        <p>Tente de novo. Se continuar, volte ao início e avise o suporte.</p>
        <div className="actions">
          <button className="primary" onClick={() => this.setState({ failed: false })}>Tentar de novo</button>
          <a className="button" href="#/">Voltar ao início</a>
        </div>
      </Empty>
    )
  }
}

export function PageHead({ title, sub, children }: { title: string; sub?: ReactNode; children?: ReactNode }) {
  return (
    <header className="page-head">
      <div>
        <h1>{title}</h1>
        {sub && <p>{sub}</p>}
      </div>
      {children && <div className="actions">{children}</div>}
    </header>
  )
}

export function Dialog({ title, close, children }: { title: string; close: () => void; children: ReactNode }) {
  const ref = useRef<HTMLDialogElement>(null)
  const id = useId()
  useEffect(() => {
    const dialog = ref.current
    dialog?.showModal()
    return () => dialog?.close()
  }, [])
  return (
    <dialog
      ref={ref}
      aria-labelledby={id}
      onCancel={(e) => {
        e.preventDefault()
        close()
      }}
      onMouseDown={(e) => e.target === ref.current && close()}
    >
      <div className="dialog">
        <header>
          <h2 id={id}>{title}</h2>
          <button type="button" className="icon" aria-label="Fechar" onClick={close}>
            <X />
          </button>
        </header>
        {children}
      </div>
    </dialog>
  )
}

export function Field({ label, hint, children }: { label: string; hint?: ReactNode; children: ReactNode }) {
  return (
    <label className="field">
      <span>{label}</span>
      {children}
      {hint && <small>{hint}</small>}
    </label>
  )
}

export function Segmented<T extends string | number | boolean>({
  label, value, options, change,
}: {
  label: string
  value: T
  options: [T, string][]
  change: (v: T) => void
}) {
  return (
    <div className="segmented" role="group" aria-label={label}>
      {options.map(([key, text]) => (
        <button key={String(key)} type="button" aria-pressed={key === value} onClick={() => change(key)}>
          {text}
        </button>
      ))}
    </div>
  )
}
