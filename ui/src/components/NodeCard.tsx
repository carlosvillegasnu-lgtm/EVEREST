import { Handle, Position, type NodeProps, type Node } from '@xyflow/react'
import { fmt, fmtVolume } from '../api'
import { categoryColor } from '../categories'
import type { NodeInstance, NodeResult, NodeTypeInfo } from '../types'

export type CardData = { inst: NodeInstance; type?: NodeTypeInfo; result?: NodeResult; isDisplay: boolean; touched: boolean; pending: boolean; running?: boolean; dim?: boolean; reqs?: { pass: number; fail: number } }
export type CardNode = Node<CardData, 'card'>

export const GROUP_LABEL: Record<string, string> = { requisitos: 'Requisitos', concepto: 'Concepto', geometria: 'Geometría', analisis: 'Análisis', optimizacion: 'Optimización', proceso: 'Adaptación al proceso' }
export const CATEGORY_COLOR: Record<string, string> = { Primitivas: '#8f959c', Booleanas: '#8f959c', Modificadores: '#8f959c', Conectores: '#f2a33a' }

function mainMetric(r?: NodeResult): string {
  const m = r?.metrics
  if (!m) return '–'
  if (m.overhang_area_mm2 !== undefined) return `${m.overhang_pct?.toLocaleString('es-ES', { maximumFractionDigits: 1 })} % en voladizo`
  if (m.thin_volume_mm3 !== undefined) return m.thin_volume_mm3 > 0 ? `${m.thin_pct?.toLocaleString('es-ES', { maximumFractionDigits: 1 })} % fino` : 'sin paredes finas'
  return m.volume_mm3 !== undefined ? fmtVolume(m.volume_mm3) : '–'
}

/** A node shows what you scan for: its name, whether it is good, its key values and its main result. */
export default function NodeCard({ data, selected }: NodeProps<CardNode>) {
  const { inst, type, result, isDisplay, touched, pending, running, dim, reqs } = data
  const shown = (type?.params ?? []).filter(p => !['x', 'y', 'z'].includes(p.name) || inst.params[p.name] !== 0).slice(0, 3)
  const inputs = type?.inputs ?? []
  const status = running ? 'running' : pending ? 'pending' : result?.status ?? 'pending'
  const when = running ? 'calculando' : pending ? 'en cola'
    : result?.status === 'computed' ? `${Math.round(result.ms)} ms` : result?.status === 'cached' ? 'en caché'
    : result?.status === 'incomplete' ? 'sin entradas' : result?.status === 'error' ? 'error' : ''
  const title = `${inst.id}: ${type?.label ?? inst.type} (${type?.category ?? ''})`
  return (
    <div className={`node ${selected ? 'selected' : ''} ${touched ? 'sherpa-touch' : ''} ${dim ? 'dim' : ''}`} title={title}
      style={{ ['--cat' as string]: categoryColor(type?.category) }}>
      <div className="hd">
        <span className={`mark ${status}`} aria-label={when} />
        <span className="t">{inst.label || type?.label || inst.type}</span>
        {reqs && (reqs.pass + reqs.fail) > 0 && <span className={`rq ${reqs.fail ? 'fail' : 'ok'}`} title={`${reqs.pass} de ${reqs.pass + reqs.fail} requisitos cumplen`}>{reqs.fail ? '✗' : '✓'} {reqs.pass}/{reqs.pass + reqs.fail}</span>}
        {isDisplay && <span className="eye" title="Se ve en el visor">◉</span>}
      </div>
      {inputs.length > 0 && <div className="ins">{inputs.map(p => <div className="in" key={p.name}>{p.label}{p.optional && <span className="opt"> (opcional)</span>}</div>)}</div>}
      {shown.length > 0 && (
        <div className="bd">
          {shown.map(p => (
            <div className="row" key={p.name}><span>{p.label}</span>
              <b>{p.kind === 'text' ? (inst.texts?.[p.name] ?? '').split(/[\\/]/).pop() || 'sin fichero' : fmt(inst.params[p.name] ?? p.default, p.unit)}</b></div>
          ))}
        </div>
      )}
      <div className="ft">
        <span className="main-metric">{mainMetric(result)}</span>
        <span className={`when ${running || pending ? 'live' : ''}`}>{when}</span>
      </div>
      {result?.error && <div className="err">{result.error}</div>}
      {inputs.map((p, i) => (
        <Handle key={p.name} type="target" position={Position.Left} id={p.name} style={{ top: 37 + 11 + 22 * i }} />
      ))}
      {(type?.outputs ?? []).map(p => <Handle key={p.name} type="source" position={Position.Right} id={p.name} style={{ top: 18 }} />)}
    </div>
  )
}
