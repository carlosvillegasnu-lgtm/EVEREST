import { useEffect, useMemo, useRef, useState } from 'react'
import { api } from '../api'
import type { AppState, LogEntry } from '../types'
import type { Toast } from '../App'

interface Props { state: AppState; open: boolean; onToggle: () => void; onToast: (t: Toast) => void }

type Item = { kind: 'message'; e: LogEntry } | { kind: 'actions'; time: string; lines: string[] }

function ago(iso: string) {
  const s = (Date.now() - new Date(iso).getTime()) / 1000
  if (s < 60) return 'hace un momento'
  if (s < 3600) return `hace ${Math.round(s / 60)} min`
  if (s < 86400) return `hace ${Math.round(s / 3600)} h`
  return new Date(iso).toLocaleDateString('es-ES')
}

const Mountain = () => (
  <svg width="18" height="18" viewBox="0 0 32 32" aria-hidden><path d="M2 28 L13 8 L18 16 L21 12 L30 28Z" fill="currentColor" /></svg>
)

/** Sherpa's panel: what Sherpa is doing and the conversation. Messages are stored in the project; Sherpa reads them from Claude. */
export default function SherpaPanel({ state, open, onToggle, onToast }: Props) {
  const [text, setText] = useState('')
  const [expanded, setExpanded] = useState<Set<number>>(new Set())
  const [seen, setSeen] = useState(state.log.length)
  const body = useRef<HTMLDivElement>(null)

  // Conversation = messages + Sherpa's actions grouped in runs; the user's own edits stay in the Registro tab.
  const items = useMemo(() => {
    const out: Item[] = []
    for (const e of state.log) {
      if (e.kind === 'message') out.push({ kind: 'message', e })
      else if (e.actor === 'sherpa') {
        const last = out[out.length - 1]
        if (last?.kind === 'actions') last.lines.push(e.summary)
        else out.push({ kind: 'actions', time: e.time, lines: [e.summary] })
      }
    }
    return out.slice(-80)
  }, [state.log])

  useEffect(() => { if (open) setSeen(state.log.length) }, [open, state.log.length])
  useEffect(() => { body.current?.scrollTo({ top: body.current.scrollHeight }) }, [items.length, open])

  const lastSherpa = [...state.log].reverse().find(e => e.actor === 'sherpa')
  const working = state.evaluating && state.log.at(-1)?.actor === 'sherpa'
  const unread = state.log.slice(seen).filter(e => e.actor === 'sherpa').length
  const status = working
    ? `Trabajando${state.progress ? `, paso ${state.progress.index} de ${state.progress.total}` : '…'}`
    : lastSherpa ? `Última acción ${ago(lastSherpa.time)}` : 'Esperando instrucciones'

  const send = async () => {
    const t = text.trim()
    if (!t) return
    try { await api.ops([{ op: 'message', text: t }]); setText('') }
    catch (e) { onToast({ text: (e as Error).message, kind: 'error' }) }
  }

  if (!open) return (
    <aside className="sherpa rail" aria-label="Sherpa (plegado)">
      <button className="rail-btn" onClick={onToggle} title="Abrir Sherpa (Ctrl+.)">
        <Mountain />{unread > 0 && <span className="dot-count">{unread}</span>}
        <span className="rail-label">Sherpa</span>
      </button>
    </aside>
  )

  return (
    <aside className="sherpa" aria-label="Sherpa">
      <div className="sh-head">
        <span className={`sh-avatar ${working ? 'busy' : ''}`}><Mountain /></span>
        <div className="sh-title"><b>Sherpa</b><span>{status}</span></div>
        <button className="icon-btn" onClick={onToggle} title="Plegar (Ctrl+.)">⟩</button>
      </div>
      <div className="sh-body" ref={body}>
        {items.length === 0 && (
          <div className="sh-empty">
            Aquí verás lo que hace Sherpa y vuestra conversación.<br />
            Escríbele abajo: Sherpa lee estos mensajes cuando le hablas desde la app de Claude.
          </div>
        )}
        {items.map((it, i) => it.kind === 'message' ? (
          <div key={i} className={`bubble ${it.e.actor === 'sherpa' ? 'from-sherpa' : 'from-user'}`}>
            <div className="txt">{it.e.summary}</div>
            <div className="meta">{it.e.actor === 'sherpa' ? 'Sherpa' : 'Tú'}, {new Date(it.e.time).toLocaleTimeString('es-ES', { hour: '2-digit', minute: '2-digit' })}</div>
          </div>
        ) : (
          <div key={i} className="actions-run">
            <button className="run-head" onClick={() => setExpanded(s => { const n = new Set(s); n.has(i) ? n.delete(i) : n.add(i); return n })}>
              Sherpa hizo {it.lines.length} {it.lines.length === 1 ? 'cambio' : 'cambios'}
              <span className="run-time">{new Date(it.time).toLocaleTimeString('es-ES', { hour: '2-digit', minute: '2-digit' })}</span>
              <span className="chev">{expanded.has(i) || it.lines.length <= 3 ? '▾' : '▸'}</span>
            </button>
            {(expanded.has(i) || it.lines.length <= 3) && <ul>{it.lines.map((l, k) => <li key={k}>{l}</li>)}</ul>}
          </div>
        ))}
        {working && state.progress && (
          <div className="sh-progress">
            Calculando {state.progress.index} de {state.progress.total}: {state.graph.nodes.find(n => n.id === state.progress!.node)?.label || state.progress.node}
            <span className="bar"><i style={{ width: `${(100 * (state.progress.index - 1)) / state.progress.total}%` }} /></span>
          </div>
        )}
      </div>
      <div className="sh-input">
        <textarea value={text} rows={2} placeholder="Escribe a Sherpa…" onChange={e => setText(e.target.value)}
          onKeyDown={e => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); send() } }} />
        <button className="btn primary" onClick={send} disabled={!text.trim()}>Enviar</button>
        <div className="hint">Sherpa lee estos mensajes cuando le hablas desde la app de Claude.</div>
      </div>
    </aside>
  )
}
