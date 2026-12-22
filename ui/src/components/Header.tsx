import { useEffect, useRef, useState } from 'react'
import { api, type Op } from '../api'
import type { AppState, StepStatus } from '../types'
import type { Toast } from '../App'
import ProjectMenu from './ProjectMenu'

const VOXELS = ['1', '0.5', '0.3', '0.2', '0.15', '0.1', '0.05']
const VOXEL_NOTE: Record<string, string> = { '0.5': 'borrador', '0.3': 'trabajo', '0.15': 'final', '0.1': 'final fino' }
const STATE: Record<StepStatus, string> = { pending: 'Pendiente', in_progress: 'En curso', ok: 'Cumple', fail: 'No cumple' }

interface Props { state: AppState; onToast: (t: Toast) => void; run: (ops: Op[]) => void; phase: string; onPhase: (id: string) => void; onRequirements: () => void }

export default function Header({ state, onToast, run, phase, onPhase, onRequirements }: Props) {
  const [open, setOpen] = useState(false)
  const menu = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (!open) return
    const close = (e: MouseEvent) => { if (!menu.current?.contains(e.target as Node)) setOpen(false) }
    window.addEventListener('mousedown', close); return () => window.removeEventListener('mousedown', close)
  }, [open])

  const steps = state.process.steps
  const current = steps.find(s => s.id === phase)
  const project = state.project || 'Proyecto'
  const reqs = state.requirements ?? []
  const passed = reqs.filter(r => r.pass === true).length
  const failed = reqs.filter(r => r.pass === false).length
  const compliance = reqs.length === 0 ? '' : failed > 0 ? 'fail' : passed === reqs.length ? 'ok' : ''
  const complianceText = reqs.length === 0 ? 'Sin requisitos definidos'
    : `Cumple ${passed} de ${reqs.length}`
  const r = state.report, p = state.progress
  const calc = state.stopped ? 'Cálculo detenido'
    : state.evaluating
    ? `Calculando ${p ? `${p.index} de ${p.total}: ${state.graph.nodes.find(n => n.id === p.node)?.label || p.node}` : '…'}`
    : r ? `Listo en ${(r.total_ms / 1000).toLocaleString('es-ES', { maximumFractionDigits: 1 })} s` : 'Listo'
  const calcTitle = r ? `${r.computed} nodos calculados, ${r.cached} desde caché` : undefined
  const call = (f: () => Promise<unknown>) => f().catch(e => onToast({ text: (e as Error).message, kind: 'error' }))

  return (
    <header className="header">
      <div className="brand">
        <svg width="22" height="22" viewBox="0 0 32 32" aria-hidden><path d="M2 28 L13 8 L18 16 L21 12 L30 28Z" fill="#f2a33a" /><path d="M13 8 L10.5 12.5 L13 11.5 L15.5 12.5Z" fill="#ece8e0" /></svg>
        EVEREST
      </div>
      <nav className="crumbs" aria-label="Ubicación">
        <ProjectMenu name={project} folder={state.folder} onToast={onToast} />
        <span className="sep">/</span>
        <div style={{ position: 'relative' }} ref={menu}>
          <button className="phase-btn" onClick={() => setOpen(o => !o)} aria-haspopup="menu" aria-expanded={open}>
            <span className={`sdot ${current?.status}`} />{current?.name}<span style={{ color: 'var(--faint)' }}>▾</span>
          </button>
          {open && (
            <div className="phase-menu" role="menu">
              {steps.filter(s => !s.parent).map(s => (
                <button key={s.id} role="menuitem" className={`${s.id === phase ? 'on' : ''} ${s.parent ? 'child' : ''}`}
                  onClick={() => { if (!s.parent) { onPhase(s.id); setOpen(false) } }}
                  style={s.parent ? { cursor: 'default' } : undefined} title={s.note ?? s.description}>
                  <span className={`sdot ${s.status}`} />
                  <span style={{ fontWeight: s.parent ? 400 : 600 }}>{s.name}</span>
                  <span className={`state ${s.status}`}>{STATE[s.status]}</span>
                  {!s.parent && <span className="sub">{s.description}</span>}
                </button>
              ))}
            </div>
          )}
        </div>
      </nav>
      <div className="spacer" />
      <button className={`compliance ${compliance}`} onClick={onRequirements}
        title={reqs.length ? reqs.map(r => `${r.pass ? '✓' : r.pass === false ? '✗' : '·'} ${r.name}`).join('\n') : 'Define requisitos en la pestaña Requisitos'}>
        <span className={`sdot ${compliance === 'ok' ? 'ok' : compliance === 'fail' ? 'fail' : ''}`} />{complianceText}
      </button>
      <span className={`calc ${state.evaluating ? 'busy' : ''}`} title={calcTitle} aria-live="polite">
        {calc}
        {state.evaluating && p && <span className="bar"><i style={{ width: `${(100 * (p.index - 1)) / p.total}%` }} /></span>}
      </span>
      {state.evaluating && !state.stopped && <button className="btn small" onClick={() => call(() => api.stop())} title="Detiene el cálculo en curso (también una simulación). Lo ya calculado se conserva">Detener</button>}
      {state.stopped && <button className="btn small primary" onClick={() => call(() => api.resume())} title="Vuelve a calcular lo que falta">Recalcular</button>}
      <label className="voxel" title="Resolución de la geometría. Trabaja en borrador o trabajo (rápido) y pasa a final antes de exportar: cada mitad de vóxel cuesta unas 8 veces más tiempo">
        Vóxel
        <select className="select" value={state.graph.settings.voxel_mm}
          onChange={e => run([{ op: 'set_setting', key: 'voxel_mm', value: e.target.value }])}>
          {[...new Set([...VOXELS, state.graph.settings.voxel_mm])].map(v => <option key={v} value={v}>{v.replace('.', ',')} mm{VOXEL_NOTE[v] ? `, ${VOXEL_NOTE[v]}` : ''}</option>)}
        </select>
      </label>
      <button className="btn ghost" disabled={!state.can_undo} onClick={() => call(api.undo)} title="Deshacer (Ctrl+Z)">↶ Deshacer</button>
      <button className="btn ghost" disabled={!state.can_redo} onClick={() => call(api.redo)} title="Rehacer (Ctrl+Y)">↷ Rehacer</button>
    </header>
  )
}
