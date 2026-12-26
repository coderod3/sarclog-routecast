import { useEffect, useId, useState } from 'react'
import { api, displayError } from './api'
import type { Place } from './api'

export function Address({
  label, value, change,
}: {
  label: string
  value: Place | null
  change: (p: Place | null) => void
}) {
  const [text, setText] = useState(value?.label ?? '')
  const [open, setOpen] = useState(false)
  const [items, setItems] = useState<Place[]>([])
  const [message, say] = useState('')
  const [focus, setFocus] = useState(0)
  const id = useId()
  const query = text.trim()
  useEffect(() => {
    if (!open || query.length < 3 || query === value?.label) return
    const ctrl = new AbortController()
    const timer = setTimeout(() => {
      say('Buscando')
      api<Place[]>('product/places?q=' + encodeURIComponent(query), undefined, 'GET', ctrl.signal)
        .then((found) => {
          setItems(found)
          setFocus(0)
          say(found.length ? '' : 'Nada encontrado. Tente cidade e estado.')
        })
        .catch((e) => !ctrl.signal.aborted && say(displayError(e)))
    }, 350)
    return () => {
      clearTimeout(timer)
      ctrl.abort()
    }
  }, [query, open, value])
  const pick = (p: Place) => {
    setText(p.label)
    change(p)
    setItems([])
    setOpen(false)
  }
  return (
    <div className="address">
      <label className="field">
        <span>{label}</span>
        <input
          role="combobox"
          aria-expanded={open && items.length > 0}
          aria-controls={id}
          autoComplete="off"
          required
          placeholder="Cidade ou endereço"
          value={text}
          onFocus={() => setOpen(true)}
          onBlur={() => setOpen(false)}
          onChange={(e) => {
            setText(e.target.value)
            setItems([])
            say('')
            if (value) change(null)
            setOpen(true)
          }}
          onKeyDown={(e) => {
            if (e.key === 'Escape') setOpen(false)
            if (!items.length || !open) return
            if (e.key === 'Enter') {
              e.preventDefault()
              pick(items[focus])
            }
            if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
              e.preventDefault()
              setFocus((focus + (e.key === 'ArrowDown' ? 1 : -1) + items.length) % items.length)
            }
          }}
        />
      </label>
      {open && (items.length > 0 || message) && (
        <div className="suggest" id={id} role="listbox">
          {message && <small>{message}</small>}
          {items.map((p, i) => (
            <button
              type="button"
              role="option"
              aria-selected={i === focus}
              key={i}
              onMouseDown={(e) => e.preventDefault()}
              onClick={() => pick(p)}
            >
              {p.label}
            </button>
          ))}
        </div>
      )}
    </div>
  )
}
