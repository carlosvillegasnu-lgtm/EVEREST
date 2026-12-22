import { useEffect, useState } from 'react'
import { api, fmt, fmtMass, fmtMetric, fmtVolume, type Op } from '../api'
import type { AppState, Material, MetricDef, NodeTypeInfo, ParamDef } from '../types'
import Requirements from './Requirements'
import type { Toast } from '../App'

interface Props { state: AppState; types: Record<string, NodeTypeInfo>; selected: string | null; run: (ops: Op[]) => void; onToast: (t: Toast) => void
  tab: 'params' | 'req' | 'log'; onTab: (t: 'params' | 'req' | 'log') => void; meta: { materials: Material[]; metrics: MetricDef[] } }

const ANALYSIS_METRICS = ['overhang_area_mm2', 'overhang_pct', 'thin_volume_mm3', 'thin_pct', 'max_von_mises_mpa', 'safety_factor', 'max_displacement_mm', 'selected_area_mm2', 'longest_route_mm', 'fluid_volume_mm3']
// preparation and process nodes: what each one measures, in the order it reads best
const PREP_METRICS = ['parts', 'build_height_mm', 'plate_use_pct', 'tilt_deg', 'rot_x_deg', 'rot_y_deg', 'rot_z_deg', 'support_estimate_mm3', 'support_estimate_before_mm3',
  'support_contact_mm2', 'support_volume_mm3', 'support_region_mm3', 'support_on_part_pct', 'support_max_height_mm',
  'layers', 'build_time_h', 'scan_time_h', 'recoat_time_h', 'hatch_length_m', 'contour_length_m', 'support_length_m', 'cli_check_error_pct',
  'max_displacement_build_mm', 'max_displacement_cut_mm', 'max_residual_stress_mpa', 'residual_vs_yield_pct', 'max_support_stress_mpa',
  'max_recoater_rise_mm', 'recoater_risk_layers', 'sim_layers', 'cell_mm', 'heat_risk_pct', 'heat_max_index',
  'predicted_tip_rise_mm', 'inherent_strain_permil', 'calibrated_strain_permil', 'calibration_scale',
  'deviation_before_mm', 'deviation_after_mm', 'improvement_pct', 'max_compensation_mm', 'plate_x_mm', 'plate_y_mm', 'max_height_mm']
const EXTRA_LABELS: Record<string, [string, string]> = {
  parts: ['Piezas', ''], plate_use_pct: ['Ocupación de la placa', '%'], tilt_deg: ['Inclinación', '°'], rot_x_deg: ['Giro X', '°'], rot_y_deg: ['Giro Y', '°'], rot_z_deg: ['Giro Z', '°'],
  support_estimate_mm3: ['Soporte estimado', 'mm³'], support_estimate_before_mm3: ['Soporte estimado antes', 'mm³'],
  support_region_mm3: ['Volumen de la zona soportada', 'mm³'], support_on_part_pct: ['Soporte apoyado en la pieza', '%'], support_max_height_mm: ['Altura máxima de soporte', 'mm'],
  layers: ['Capas', ''], scan_time_h: ['Tiempo de exposición', 'h'], recoat_time_h: ['Tiempo de recubrimiento', 'h'], hatch_length_m: ['Longitud de rayado', 'm'],
  contour_length_m: ['Longitud de contornos', 'm'], support_length_m: ['Longitud en soportes', 'm'], cli_check_error_pct: ['Diferencia CLI–pieza', '%'],
  max_displacement_build_mm: ['Deformación en la placa', 'mm'], max_displacement_cut_mm: ['Deformación tras el corte', 'mm'], residual_vs_yield_pct: ['Tensión residual / límite elástico', '%'],
  max_support_stress_mpa: ['Tensión en soportes (elástica)', 'MPa'], recoater_risk_layers: ['Capas con riesgo de rasqueta', ''], sim_layers: ['Capas de cálculo', ''], cell_mm: ['Celda', 'mm'],
  heat_max_index: ['Índice de calor máximo', ''], predicted_tip_rise_mm: ['Subida prevista de la punta', 'mm'], inherent_strain_permil: ['Deformación inherente', '‰'],
  calibrated_strain_permil: ['Deformación calibrada', '‰'], calibration_scale: ['Factor de calibración', ''], deviation_before_mm: ['Desviación sin compensar', 'mm'],
  improvement_pct: ['Mejora', '%'], max_compensation_mm: ['Compensación máxima', 'mm'], plate_x_mm: ['Placa X', 'mm'], plate_y_mm: ['Placa Y', 'mm'], max_height_mm: ['Altura máxima', 'mm'],
  thin_pct: ['Volumen con pared fina', '%'], selected_area_mm2: ['Área elegida', 'mm²'], longest_route_mm: ['Ruta más larga', 'mm'],
  fluid_volume_mm3: ['Volumen de fluido', 'mm³'], elements: ['Elementos', ''], brep_faces: ['Caras B-rep', ''],
}
const FORMAT_LABEL: Record<string, string> = { step: 'STEP (exacto)', stl: 'STL', '3mf': '3MF', cli: 'CLI (capas)', vtu: 'VTU (ParaView)' }

function ParamField({ def, value, text, onCommit }: { def: ParamDef; value: number; text?: string; onCommit: (text: string) => void }) {
  if (def.options?.length || def.kind === 'bool') {
    const opts = def.options ?? [{ value: '1', label: 'Sí' }, { value: '0', label: 'No' }]
    const cur = def.kind === 'bool' ? (value >= 0.5 ? '1' : '0') : (text ?? def.default_text ?? '')
    return (
      <div className="field">
        <label>{def.label}</label>
        <select className="select" value={cur} onChange={e => onCommit(e.target.value)}>
          {opts.map(o => <option key={o.value} value={o.value}>{o.label}</option>)}
        </select>
        {def.help && <p className="help">{def.help}</p>}
      </div>
    )
  }
  const shown = def.kind === 'text' ? (text ?? '') : fmt(value, def.unit).replace(/\u00a0/g, ' ')
  const [draft, setDraft] = useState(shown)
  useEffect(() => setDraft(shown), [shown])
  const commit = () => { if (draft.trim() !== shown) onCommit(draft.trim()) }
  return (
    <div className={`field ${def.kind === 'text' ? 'wide' : ''}`}>
      <label>{def.label}</label>
      <input className={`input`} value={draft} onChange={e => setDraft(e.target.value)} onBlur={commit}
        onKeyDown={e => { if (e.key === 'Enter') (e.target as HTMLInputElement).blur(); if (e.key === 'Escape') setDraft(shown) }} />
      {def.help && <p className="help">{def.help}</p>}
    </div>
  )
}

export default function Inspector({ state, types, selected, run, onToast, tab, onTab: setTab, meta }: Props) {
  const [format, setFormat] = useState('stl')
  const [formats, setFormats] = useState<string[]>([])
  const [layer, setLayer] = useState('0,04')
  const [seenLog, setSeenLog] = useState(state.log.length)
  useEffect(() => { if (tab === 'log') setSeenLog(state.log.length) }, [tab, state.log.length])
  const unseenSherpa = state.log.slice(seenLog).filter(e => e.actor === 'sherpa').length

  const id = selected ?? state.graph.display
  const inst = state.graph.nodes.find(n => n.id === id)
  const type = inst ? types[inst.type] : undefined
  const result = state.report?.nodes.find(n => n.node === id)

  const resultKey = selected ? state.report?.nodes.find(r => r.node === selected)?.key : undefined
  useEffect(() => {
    if (!selected || !resultKey) { setFormats([]); return }
    api.formats(selected).then(r => setFormats(r.formats)).catch(() => setFormats([]))
  }, [selected, resultKey])

  return (
    <div className="inspector">
      <div className="tabs">
        <button className={tab === 'params' ? 'on' : ''} onClick={() => setTab('params')}>Parámetros</button>
        <button className={tab === 'req' ? 'on' : ''} onClick={() => setTab('req')}>
          Requisitos{state.requirements.length > 0 && <span className={`count ${state.requirements.some(r => r.pass === false) ? 'bad' : ''}`}>{state.requirements.filter(r => r.pass).length}/{state.requirements.length}</span>}
        </button>
        <button className={tab === 'log' ? 'on' : ''} onClick={() => setTab('log')}>
          Registro{unseenSherpa > 0 && <span className="count">Sherpa +{unseenSherpa}</span>}
        </button>
      </div>
      {tab === 'req' ? (
        <Requirements state={state} types={types} run={run} meta={meta} selected={selected} />
      ) : tab === 'params' ? (
        <div className="pane">
          {!inst || !type ? <p className="desc">Selecciona un nodo para ver y cambiar sus parámetros. Con varios seleccionados, usa la barra que aparece abajo en el grafo.</p> : (
            <>
              <h3>{inst.label || type.label}</h3>
              <div className="kind">{type.label}, identificador «{inst.id}»</div>
              <p className="desc">{type.description}</p>
              
              {type.params.map(p => (
                <ParamField key={p.name} def={p} value={inst.params[p.name] ?? p.default} text={inst.texts?.[p.name]}
                  onCommit={text => run([{ op: 'set_params', node: inst.id, params: { [p.name]: text } }])} />
              ))}
              {type.params.length === 0 && <p className="desc">Este nodo no tiene parámetros: combina sus entradas.</p>}
              {result && (
                <div className="metrics">
                  <div className="metric"><div className="k">Volumen</div><div className="v">{result.metrics.volume_mm3 !== undefined ? fmtVolume(result.metrics.volume_mm3) : '—'}</div></div>
                  <div className="metric"><div className="k">Tamaño (mm)</div><div className="v">{result.metrics.size_x_mm !== undefined ? `${result.metrics.size_x_mm} × ${result.metrics.size_y_mm} × ${result.metrics.size_z_mm}` : '—'}</div></div>
                  {result.metrics.volume_mm3 !== undefined && <div className="metric"><div className="k">Masa en {state.material?.name}</div><div className="v">{fmtMass(result.metrics.volume_mm3 / 1000 * (state.material?.density ?? 0))}</div></div>}
                  {[...ANALYSIS_METRICS, ...PREP_METRICS, ...Object.keys(result.metrics).filter(k => /^freq_\d+_hz$/.test(k)), 'brep_faces', 'elements'].filter(k => result.metrics[k] !== undefined).map(k => {
                    const d = meta.metrics.find(m => m.id === k)
                    const fm = /^freq_(\d+)_hz$/.exec(k)
                    const [label, unit] = d ? [d.label, d.unit] : fm ? [`Modo ${fm[1]}`, 'Hz'] : EXTRA_LABELS[k] ?? [k, '']
                    return <div className="metric" key={k}><div className="k">{label}</div><div className="v">{fmtMetric(result.metrics[k], unit)}</div></div>
                  })}
                  <div className="metric"><div className="k">Estado</div><div className="v" style={{ fontSize: 13 }}>{{ computed: 'Calculado', cached: 'Desde caché', incomplete: 'Incompleto', error: 'Error' }[result.status]}</div></div>
                  <div className="metric"><div className="k">Tiempo</div><div className="v">{result.status === 'computed' ? `${Math.round(result.ms)} ms` : '0 ms'}</div></div>
                </div>
              )}
              {result?.error && <p className="desc" style={{ color: 'var(--fail)', marginTop: 10 }}>{result.error}</p>}
              <div className="actions">
                <button className="btn" onClick={() => run([{ op: 'set_display', node: inst.id }])}>◉ Ver en visor</button>
                {formats.length > 0 && <span className="export">
                  <select className="select fmt" value={formats.includes(format) ? format : formats[0]} onChange={e => setFormat(e.target.value)} aria-label="Formato">
                    {formats.map(f => <option key={f} value={f}>{FORMAT_LABEL[f] ?? f.toUpperCase()}</option>)}
                  </select>
                  {(formats.includes(format) ? format : formats[0]) === 'cli' && (
                    <label className="layer" title="Espesor de capa de los cortes">capa
                      <input className="input num" value={layer} onChange={e => setLayer(e.target.value)} aria-label="Espesor de capa en mm" /> mm
                    </label>
                  )}
                  <button className="btn" onClick={() => {
                    const f = formats.includes(format) ? format : formats[0]
                    api.exportFile(inst.id, f, f === 'cli' ? Number(layer.replace(',', '.')) : undefined)
                      .then(r => onToast({ text: `Exportado: ${r.path}`, kind: 'info' })).catch(e => onToast({ text: e.message, kind: 'error' }))
                  }}>Exportar</button>
                </span>}
                <button className="btn danger" onClick={() => run([{ op: 'remove_node', node: inst.id }])}>Eliminar</button>
              </div>
            </>
          )}
        </div>
      ) : (
        <div className="pane">
          <ul className="log">
            {[...state.log].reverse().map((e, i) => (
              <li key={i}>
                <span className="time">{new Date(e.time).toLocaleTimeString('es-ES')}</span>
                <span className={`who ${e.actor === 'sherpa' ? 'sherpa' : 'user'}`}>{e.actor === 'sherpa' ? 'Sherpa' : 'Tú'}</span>
                <span>{e.summary}</span>
              </li>
            ))}
            {state.log.length === 0 && <p className="desc">Aún no hay acciones.</p>}
          </ul>
        </div>
      )}
    </div>
  )
}
