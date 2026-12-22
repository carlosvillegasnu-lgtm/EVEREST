import { useEffect, useRef, useState } from 'react'
import { api } from '../api'
import type { ProjectInfo } from '../types'
import type { Toast } from '../App'

interface Props { name: string; folder: string; onToast: (t: Toast) => void }

/** The project name opens the menu: switch to a recent project, start a new one or save a copy under another name. */
export default function ProjectMenu({ name, folder, onToast }: Props) {
  const [open, setOpen] = useState(false)
  const [list, setList] = useState<ProjectInfo[]>([])
  const [examples, setExamples] = useState<{ name: string; about: string }[]>([])
  const [mode, setMode] = useState<'new' | 'save_as' | null>(null)
  const [draft, setDraft] = useState('')
  const box = useRef<HTMLDivElement>(null)

  useEffect(() => {
    if (!open) { setMode(null); return }
    api.projects().then(r => { setList(r.projects); setExamples(r.examples ?? []) }).catch(() => setList([]))
    const close = (e: MouseEvent) => { if (!box.current?.contains(e.target as Node)) setOpen(false) }
    window.addEventListener('mousedown', close); return () => window.removeEventListener('mousedown', close)
  }, [open])

  const act = (action: 'new' | 'open' | 'save_as' | 'example', n: string) =>
    api.project(action, n).then(r => { onToast({ text: r.line, kind: 'info' }); setOpen(false) })
      .catch(e => onToast({ text: (e as Error).message, kind: 'error' }))

  return (
    <div style={{ position: 'relative' }} ref={box}>
      <button className="project-btn" onClick={() => setOpen(o => !o)} title={folder} aria-haspopup="menu" aria-expanded={open}>
        {name}<span style={{ color: 'var(--faint)' }}>▾</span>
      </button>
      {open && (
        <div className="phase-menu project-menu" role="menu">
          {mode ? (
            <form className="pm-form" onSubmit={e => { e.preventDefault(); if (draft.trim()) act(mode, draft.trim()) }}>
              <label>{mode === 'new' ? 'Nombre del proyecto nuevo' : 'Guardar una copia como'}</label>
              <input className="input" autoFocus value={draft} onChange={e => setDraft(e.target.value)} placeholder="placa-fria-v2" />
              <div className="pm-row">
                <button type="button" className="btn ghost" onClick={() => setMode(null)}>Cancelar</button>
                <button type="submit" className="btn primary" disabled={!draft.trim()}>{mode === 'new' ? 'Crear proyecto' : 'Guardar copia'}</button>
              </div>
            </form>
          ) : (
            <>
              <button role="menuitem" onClick={() => { setDraft(''); setMode('new') }}><span />Proyecto nuevo…</button>
              <button role="menuitem" onClick={() => { setDraft(`${name}-copia`); setMode('save_as') }}><span />Guardar como…</button>

              {examples.length > 0 && <div className="pm-sep">Ejemplos (se abre una copia)</div>}
              {examples.map(x => (
                <button key={'ej-' + x.name} role="menuitem" className="pm-example" onClick={() => act('example', x.name)} title={x.about}>
                  <span />{x.name}<span className="about">{x.about.split('\n')[0]}</span>
                </button>
              ))}
              {list.length > 0 && <div className="pm-sep">Proyectos</div>}
              {list.map(p => (
                <button key={p.name} role="menuitem" className={p.current ? 'on' : ''} disabled={p.current} onClick={() => act('open', p.name)}>
                  <span />{p.name}
                  <span className="state">{new Date(p.modified).toLocaleDateString('es-ES', { day: 'numeric', month: 'short' })}</span>
                </button>
              ))}
            </>
          )}
        </div>
      )}
    </div>
  )
}
