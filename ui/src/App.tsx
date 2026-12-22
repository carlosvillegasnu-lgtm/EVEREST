import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { api, type Op } from './api'
import type { AppState, Material, MetricDef, NodeTypeInfo } from './types'
import Header from './components/Header'
import NodeCanvas from './components/NodeCanvas'
import Viewer from './components/Viewer'
import Inspector from './components/Inspector'
import SherpaPanel from './components/SherpaPanel'
import Splitter from './components/Splitter'

export interface Toast { text: string; kind: 'error' | 'sherpa' | 'info' }

export default function App() {
  const [state, setState] = useState<AppState | null>(null)
  const [catalog, setCatalog] = useState<NodeTypeInfo[]>([])
  const [selected, setSelected] = useState<string | null>(null)
  const [step, setStep] = useState('diseno')
  const [group, setGroup] = useState('todos')
  const [sherpaOpen, setSherpaOpen] = useState(() => { const v = localStorage.getItem('sherpaOpen'); return v === null ? window.innerWidth > 1280 : v === '1' })
  const [split, setSplit] = useState(() => Number(localStorage.getItem('splitCol')) || 0.56)
  const [splitRow, setSplitRow] = useState(() => Number(localStorage.getItem('splitRow')) || 0.58)
  useEffect(() => { localStorage.setItem('sherpaOpen', sherpaOpen ? '1' : '0') }, [sherpaOpen])
  useEffect(() => { localStorage.setItem('splitCol', String(split)); localStorage.setItem('splitRow', String(splitRow)) }, [split, splitRow])
  useEffect(() => {
    const k = (e: KeyboardEvent) => {
      if (e.ctrlKey && e.key === '.') { e.preventDefault(); setSherpaOpen(o => !o) }
      const typing = e.target instanceof HTMLInputElement || e.target instanceof HTMLTextAreaElement
      if (!typing && e.ctrlKey && e.key.toLowerCase() === 'z') { e.preventDefault(); api.undo().catch(() => {}) }
      if (!typing && e.ctrlKey && e.key.toLowerCase() === 'y') { e.preventDefault(); api.redo().catch(() => {}) }
    }
    window.addEventListener('keydown', k); return () => window.removeEventListener('keydown', k)
  }, [])
  const [toast, setToast] = useState<Toast | null>(null)
  const [tab, setTab] = useState<'params' | 'req' | 'log'>('params')
  const [meta, setMeta] = useState<{ materials: Material[]; metrics: MetricDef[] }>({ materials: [], metrics: [] })
  const [touched, setTouched] = useState<Set<string>>(new Set())
  const lastLog = useRef(-1)

  const refresh = useCallback(async () => {
    const s = await api.state()
    setState(s)
    // Announce Sherpa's new actions and highlight the nodes it touched
    if (lastLog.current >= 0 && s.log.length > lastLog.current) {
      const fresh = s.log.slice(lastLog.current).filter(e => e.actor === 'sherpa')
      if (fresh.length) {
        setToast({ text: `Sherpa: ${fresh.map(e => e.summary).join(' · ')}`, kind: 'sherpa' })
        const ids = new Set<string>()
        for (const e of fresh) for (const m of e.summary.matchAll(/'([a-z0-9_-]+)'/g)) ids.add(m[1])
        setTouched(ids)
        setTimeout(() => setTouched(new Set()), 1700)
      }
    }
    lastLog.current = s.log.length
  }, [])

  useEffect(() => {
    api.catalog().then(setCatalog)
    api.meta().then(setMeta).catch(() => {})
    refresh()
    const es = new EventSource('/api/events')
    es.onmessage = () => refresh()
    return () => es.close()
  }, [refresh])

  useEffect(() => {
    if (!toast) return
    const t = setTimeout(() => setToast(null), toast.kind === 'error' ? 6000 : 4500)
    return () => clearTimeout(t)
  }, [toast])

  const run = useCallback(async (ops: Op[]) => {
    try { await api.ops(ops) } catch (e) { setToast({ text: (e as Error).message, kind: 'error' }) }
  }, [])

  const types = useMemo(() => Object.fromEntries(catalog.map(t => [t.id, t])), [catalog])

  if (!state) return <div className="placeholder"><div><b>EVEREST</b><br />Conectando con el núcleo…</div></div>

  const currentStep = state.process.steps.find(s => s.id === step)
  // a surface selector being edited takes over the viewer (picking needs it there), without changing the graph
  const selType = state.graph.nodes.find(n => n.id === selected)?.type
  const viewNode = selType === 'sel.surface' ? selected! : state.graph.display
  const displayResult = state.report?.nodes.find(n => n.node === viewNode)

  return (
    <div className={`app ${sherpaOpen ? 'sherpa-open' : ''}`}>
      <Header state={state} onToast={setToast} run={run} phase={step} onPhase={id => { setStep(id); setGroup('todos') }} onRequirements={() => setTab('req')} />
      <div className="main">
        <div className="work" style={{ ['--split' as string]: `${split * 100}%`, ['--split-row' as string]: `${splitRow * 100}%` }}>
          <div className="canvas">
            {currentStep?.has_graph ? (
              <NodeCanvas state={state} types={types} catalog={catalog} selected={selected}
                onSelect={setSelected} run={run} touched={touched} group={group} onGroup={setGroup} onToast={setToast} stages={state.process.steps.filter(s => s.parent === 'diseno')} />
            ) : (
              <div className="placeholder"><div>
                <b>{currentStep?.name}</b><br />{currentStep?.description}<br />
                <span style={{ color: 'var(--faint)' }}>Esta fase tendrá su propio espacio de trabajo en próximos campamentos.</span>
              </div></div>
            )}
          </div>
          <Splitter dir="col" onChange={setSplit} />
          <div className="right">
            <Viewer node={viewNode ?? undefined} result={displayResult} graph={state.graph} types={types}
              results={Object.fromEntries((state.report?.nodes ?? []).map(r => [r.node, r]))} run={run} />
            <Splitter dir="row" onChange={setSplitRow} />
            <Inspector state={state} types={types} selected={selected} run={run} onToast={setToast} tab={tab} onTab={setTab} meta={meta} />
          </div>
        </div>
        <SherpaPanel state={state} open={sherpaOpen} onToggle={() => setSherpaOpen(o => !o)} onToast={setToast} />
      </div>
      {toast && <div className={`toast ${toast.kind}`}>{toast.text}</div>}
    </div>
  )
}
