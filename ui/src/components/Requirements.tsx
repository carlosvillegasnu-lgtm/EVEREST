import { useState } from 'react'
import { fmtMetric, type Op } from '../api'
import type { AppState, Material, MetricDef, NodeTypeInfo } from '../types'

interface Props { state: AppState; types: Record<string, NodeTypeInfo>; run: (ops: Op[]) => void; meta: { materials: Material[]; metrics: MetricDef[] }; selected: string | null }

const OPS: Record<string, string> = { '<=': 'como máximo', '>=': 'como mínimo', '=': 'igual a' }

/** Material and the list of requirements: each one is a metric of a node, a criterion and whether it passes now. */
export default function Requirements({ state, types, run, meta, selected }: Props) {
  const nodes = state.graph.nodes
  const firstNode = selected ?? state.graph.display ?? nodes[0]?.id ?? ''
  const [draft, setDraft] = useState({ name: '', node: firstNode, metric: 'mass_g', op: '<=', value: '' })
  const set = (k: keyof typeof draft) => (e: { target: { value: string } }) => setDraft(d => ({ ...d, [k]: e.target.value }))
  const unit = meta.metrics.find(m => m.id === draft.metric)?.unit ?? ''
  const node = draft.node || firstNode
  const add = () => {
    const value = Number(draft.value.replace(',', '.'))
    if (!node || !Number.isFinite(value)) return
    const label = meta.metrics.find(m => m.id === draft.metric)?.label ?? draft.metric
    run([{ op: 'add_requirement', name: draft.name.trim() || `${label} ${OPS[draft.op]} ${draft.value} ${unit}`, node, metric: draft.metric, criterion: draft.op, value }])
    setDraft(d => ({ ...d, name: '', value: '' }))
  }
  const label = (id: string) => { const n = nodes.find(x => x.id === id); return n ? n.label || types[n.type]?.label || id : id }

  return (
    <div className="pane req">
      <div className="field">
        <label>Material de la pieza</label>
        <select className="select" value={state.material?.id} onChange={e => run([{ op: 'set_setting', key: 'material', value: e.target.value }])}>
          {meta.materials.map(m => <option key={m.id} value={m.id}>{m.name}, {m.density.toLocaleString('es-ES')} g/cm³</option>)}
        </select>
      </div>
      <p className="desc">Cambiar el material solo recalcula la masa: la geometría no se vuelve a calcular.</p>

      <ul className="req-list">
        {state.requirements.map(r => (
          <li key={r.id} className={r.pass === true ? 'ok' : r.pass === false ? 'fail' : 'unknown'}>
            <span className={`sdot ${r.pass === true ? 'ok' : r.pass === false ? 'fail' : ''}`} />
            <div className="req-body">
              <b>{r.name}</b>
              <span>{meta.metrics.find(m => m.id === r.metric)?.label ?? r.metric} de {label(r.node)}, {OPS[r.criterion] ?? r.criterion} {fmtMetric(r.target, r.unit)}</span>
              {r.problem ? <span className="req-problem">{r.problem}</span>
                : r.actual != null && <span className="req-actual">Ahora: {fmtMetric(r.actual, r.unit)}{r.pass === false ? ', no cumple' : ', cumple'}</span>}
            </div>
            <button className="btn ghost small" onClick={() => run([{ op: 'remove_requirement', id: r.id }])} title="Quitar este requisito">Quitar</button>
          </li>
        ))}
        {state.requirements.length === 0 && <li className="req-none">Aún no hay requisitos. Añade el primero abajo o pídeselo a Sherpa.</li>}
      </ul>

      <form className="req-add" onSubmit={e => { e.preventDefault(); add() }}>
        <div className="req-add-title">Añadir requisito</div>
        <input className="input" placeholder="Nombre (opcional)" value={draft.name} onChange={set('name')} />
        <div className="req-add-row">
          <select className="select" value={draft.metric} onChange={set('metric')} aria-label="Métrica">
            {meta.metrics.map(m => <option key={m.id} value={m.id}>{m.label}</option>)}
          </select>
          <span>de</span>
          <select className="select" value={node} onChange={set('node')} aria-label="Nodo">
            {nodes.map(n => <option key={n.id} value={n.id}>{n.label || types[n.type]?.label || n.id}</option>)}
          </select>
        </div>
        <div className="req-add-row">
          <select className="select" value={draft.op} onChange={set('op')} aria-label="Criterio">
            {Object.entries(OPS).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
          </select>
          <input className="input num" inputMode="decimal" placeholder="valor" value={draft.value} onChange={set('value')} />
          <span>{unit}</span>
          <button className="btn primary" type="submit" disabled={!draft.value || !node}>Añadir</button>
        </div>
      </form>
    </div>
  )
}
