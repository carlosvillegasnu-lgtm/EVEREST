import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import {
  ReactFlow, Background, BackgroundVariant, Controls, MiniMap, applyNodeChanges, useReactFlow, ReactFlowProvider, SelectionMode,
  type Connection, type Edge, type Node, type NodeChange, type OnSelectionChangeParams,
} from '@xyflow/react'
import type { Op } from '../api'
import type { AppState, NodeTypeInfo, ProcessStep } from '../types'
import NodeCard, { type CardNode } from './NodeCard'
import NodePalette, { DRAG_MIME } from './NodePalette'
import FrameNode, { type FrameNodeT } from './FrameNode'
import { ACCEPT, uploadForImport } from '../importFile'
import type { Toast } from '../App'

interface Props {
  state: AppState; types: Record<string, NodeTypeInfo>; catalog: NodeTypeInfo[]
  selected: string | null; onSelect: (id: string | null) => void; run: (ops: Op[]) => void; touched: Set<string>
  group: string; onGroup: (g: string) => void; stages: ProcessStep[]; onToast: (t: Toast) => void
}

const nodeTypes = { card: NodeCard, frame: FrameNode }
const FALLBACK = { w: 200, h: 140 }
const PAD = 18, HEAD = 34

function Canvas({ state, types, catalog, selected, onSelect, run, touched, group, onGroup, stages, onToast }: Props) {
  const fileInput = useRef<HTMLInputElement>(null)
  const [importing, setImporting] = useState<string | null>(null)
  const [dragOver, setDragOver] = useState(false)
  const { screenToFlowPosition, fitView } = useReactFlow()
  const [fitted, setFitted] = useState(false)
  const [paletteOpen, setPaletteOpen] = useState(() => localStorage.getItem('paletteOpen') !== '0')
  const flowHost = useRef<HTMLDivElement>(null)
  const results = useMemo(() => Object.fromEntries((state.report?.nodes ?? []).map(r => [r.node, r])), [state.report])
  const stale = state.evaluating || (state.report?.revision ?? -1) < state.revision
  const frames = useMemo(() => state.graph.frames ?? [], [state.graph.frames])
  const hidden = useMemo(() => new Set(frames.filter(f => f.collapsed).flatMap(f => f.nodes)), [frames])
  const frameOf = useMemo(() => Object.fromEntries(frames.flatMap(f => f.nodes.map(n => [n, f]))), [frames])

  // Card nodes are local state so drags and multi-selection feel instant; the server is told on drop.
  const [cards, setCards] = useState<CardNode[]>([])
  useEffect(() => {
    setCards(prev => {
      const was = new Map(prev.map(n => [n.id, n]))
      return state.graph.nodes.map(n => ({
        id: n.id, type: 'card' as const, position: { x: n.x, y: n.y }, hidden: hidden.has(n.id), zIndex: 1,
        selected: was.get(n.id)?.selected ?? n.id === selected, measured: was.get(n.id)?.measured,
        data: {
          inst: n, type: types[n.type], result: results[n.id], isDisplay: state.graph.display === n.id, touched: touched.has(n.id),
          pending: stale && !(state.evaluating && state.progress?.node === n.id) && state.evaluating,
          running: state.evaluating && state.progress?.node === n.id,
          reqs: { pass: (state.requirements ?? []).filter(r => r.node === n.id && r.pass === true).length, fail: (state.requirements ?? []).filter(r => r.node === n.id && r.pass === false).length },
        },
      }))
    })
  }, [state, types, results, touched, stale, group, hidden, selected])

  // Blocks are drawn behind their nodes, sized to fit them.
  const frameNodes: FrameNodeT[] = useMemo(() => frames.flatMap(f => {
    const members = cards.filter(c => f.nodes.includes(c.id))
    if (members.length === 0) return []
    const xs = members.map(c => c.position.x), ys = members.map(c => c.position.y)
    const x2 = members.map(c => c.position.x + (c.measured?.width ?? FALLBACK.w)), y2 = members.map(c => c.position.y + (c.measured?.height ?? FALLBACK.h))
    const left = Math.min(...xs) - PAD, top = Math.min(...ys) - PAD - HEAD
    const total = members.reduce((a, c) => a + (c.data.result?.metrics.volume_mm3 !== undefined ? 1 : 0), 0)
    const bad = members.filter(c => c.data.result?.status === 'error').length
    return [{
      id: `frame:${f.id}`, type: 'frame' as const, position: { x: left, y: top }, zIndex: 0, draggable: false, selectable: true,
      // Fixed size given up front: these nodes are rebuilt on every change, so they must not wait to be measured
      ...(f.collapsed ? { width: 300, height: 78 } : { width: Math.max(...x2) - left + PAD, height: Math.max(...y2) - top + PAD }),
      data: {
        id: f.id, label: f.label, collapsed: f.collapsed, count: f.nodes.length,
        summary: bad ? `${bad} con error` : `${total} de ${f.nodes.length} con resultado`,
        onRename: label => run([{ op: 'update_frame', id: f.id, label }]),
        onToggle: () => run([{ op: 'update_frame', id: f.id, collapsed: !f.collapsed }]),
        onUngroup: () => run([{ op: 'remove_frame', id: f.id }]),
      },
    }]
  }), [frames, cards, run])

  // Edges into a folded block attach to the block; edges inside it disappear.
  const edges: Edge[] = useMemo(() => {
    const seen = new Set<string>()
    const out: Edge[] = []
    for (const l of state.graph.links) {
      const fs = hidden.has(l.from_node) ? frameOf[l.from_node] : undefined
      const ft = hidden.has(l.to_node) ? frameOf[l.to_node] : undefined
      if (fs && ft && fs.id === ft.id) continue
      const e: Edge = {
        id: `${l.to_node}:${l.to_port}`,
        source: fs ? `frame:${fs.id}` : l.from_node, sourceHandle: fs ? 'out' : l.from_port,
        target: ft ? `frame:${ft.id}` : l.to_node, targetHandle: ft ? 'in' : l.to_port,
        animated: state.evaluating && state.progress?.node === l.to_node, deletable: !fs && !ft,
      }
      const key = `${e.source}>${e.target}:${e.targetHandle}`
      if (seen.has(key)) continue
      seen.add(key); out.push(e)
    }
    return out
  }, [state.graph.links, state.evaluating, state.progress, hidden, frameOf])

  // Frame the whole design once the first nodes have been measured
  useEffect(() => {
    if (fitted || cards.length === 0 || cards.some(c => !c.measured)) return
    setFitted(true)
    requestAnimationFrame(() => fitView({ padding: 0.2, maxZoom: 1, duration: 0 }))
  }, [cards, fitted, fitView])

  const selectedCards = cards.filter(c => c.selected && !c.hidden)

  const onNodesChange = useCallback((changes: NodeChange<Node>[]) => {
    const cardChanges = changes.filter(c => !('id' in c) || !String(c.id).startsWith('frame:')) as NodeChange<CardNode>[]
    setCards(ns => applyNodeChanges(cardChanges, ns))
    const ops: Op[] = []
    for (const c of changes) {
      if (c.type !== 'remove') continue
      if (c.id.startsWith('frame:')) ops.push({ op: 'remove_frame', id: c.id.slice(6) })
      else ops.push({ op: 'remove_node', node: c.id })
    }
    if (ops.length) run(ops)
  }, [run])

  const onConnect = useCallback((c: Connection) => {
    if (c.source && c.target && c.targetHandle && !c.source.startsWith('frame:') && !c.target.startsWith('frame:'))
      run([{ op: 'connect', from: c.source, from_port: c.sourceHandle ?? 'out', to: c.target, to_port: c.targetHandle }])
  }, [run])

  const onSelectionChange = useCallback(({ nodes: sel }: OnSelectionChangeParams) => {
    const ids = sel.filter(n => n.type === 'card').map(n => n.id)
    onSelect(ids.length === 1 ? ids[0] : null)
  }, [onSelect])

  // Ctrl+A selects every visible node of the graph
  useEffect(() => {
    const k = (e: KeyboardEvent) => {
      const typing = e.target instanceof HTMLInputElement || e.target instanceof HTMLTextAreaElement || e.target instanceof HTMLSelectElement
      if (!typing && e.ctrlKey && e.key.toLowerCase() === 'a') { e.preventDefault(); setCards(ns => ns.map(n => ({ ...n, selected: !n.hidden }))) }
      if (e.key === 'Escape') setCards(ns => ns.map(n => ({ ...n, selected: false })))
    }
    window.addEventListener('keydown', k); return () => window.removeEventListener('keydown', k)
  }, [])

  /** Adds a node at a screen point (default: the middle of the canvas) and selects it. */
  const add = (t: NodeTypeInfo, at?: { x: number; y: number }) => {
    const r = flowHost.current?.getBoundingClientRect()
    const p = screenToFlowPosition(at ?? { x: (r?.left ?? 0) + (r?.width ?? 600) / 2 - 100, y: (r?.top ?? 0) + (r?.height ?? 400) / 2 - 60 })
    const base = t.id.split('.').pop()!.replace(/[^a-z0-9]+/g, '_')
    let id = base, k = 2
    while (state.graph.nodes.some(n => n.id === id)) id = `${base}_${k++}`
    run([{ op: 'add_node', type: t.id, id, x: Math.round(p.x), y: Math.round(p.y) }])
    onSelect(id)
  }
  const togglePalette = () => setPaletteOpen(o => { localStorage.setItem('paletteOpen', o ? '0' : '1'); return !o })

  /** Uploads each file and adds an «Importar archivo» node shown in the viewer. */
  const importFiles = async (files: FileList | File[]) => {
    const list = Array.from(files)
    for (const [k, file] of list.entries()) {
      try {
        const { path, nodeType } = await uploadForImport(file, setImporting)
        const p = screenToFlowPosition({ x: window.innerWidth * 0.2, y: window.innerHeight * 0.35 + 40 * k })
        const id = file.name.replace(/\.[^.]+$/, '').toLowerCase().replace(/[^a-z0-9]+/g, '_').replace(/^_|_$/g, '').slice(0, 24) || 'pieza'
        const free = (base: string) => { let n = base, c = 2; while (state.graph.nodes.some(x => x.id === n)) n = `${base}_${c++}`; return n }
        const nid = free(id)
        run([{ op: 'add_node', type: nodeType, id: nid, label: file.name, x: Math.round(p.x), y: Math.round(p.y), params: { path } },
             { op: 'set_display', node: nid }])
      } catch (e) {
        onToast({ text: `${file.name}: ${(e as Error).message}`, kind: 'error' })
      }
    }
    setImporting(null)
  }


  const ids = selectedCards.map(c => c.id)
  return (
    <div className="canvas-row">
      <NodePalette catalog={catalog} onAdd={t => add(t)} open={paletteOpen} onToggle={togglePalette} />
      <div className="flow-host" ref={flowHost}>
      <div className="toolbar">
        <button className="btn" onClick={() => fileInput.current?.click()} disabled={!!importing} title="STEP (exacto), STL, 3MF o resultados de simulación (VTU…). También puedes arrastrar los ficheros al lienzo">
          Importar archivo
        </button>
        <input ref={fileInput} type="file" hidden multiple accept={ACCEPT}
          onChange={e => { if (e.target.files?.length) importFiles(e.target.files); e.target.value = '' }} />
        {importing && <span className="import-status">{importing}</span>}
      </div>
      {state.graph.nodes.length === 0 && (
        <div className="empty" style={{ zIndex: 1, pointerEvents: 'none' }}>
          El diseño está vacío.<br />Añade nodos desde el panel de la izquierda, importa un STEP o pídeselo a Sherpa.
        </div>
      )}
      {ids.length > 1 && (
        <div className="selbar">
          <span className="count">{ids.length} nodos</span>
          <button className="btn" onClick={() => run([{ op: 'add_frame', label: 'Bloque', nodes: ids }])}>Agrupar en bloque</button>
          <button className="btn danger" onClick={() => run(ids.map(id => ({ op: 'remove_node', node: id })))}>Eliminar</button>
        </div>
      )}
      {ids.length <= 1 && state.graph.nodes.length > 0 && (
        <div className="hint-line">Arrastra en vacío para seleccionar varios. Mueve la vista con el botón central o derecho.</div>
      )}
      <div className={`dropzone ${dragOver ? 'on' : ''}`}
        onDragOver={e => {
          if (e.dataTransfer.types.includes(DRAG_MIME)) { e.preventDefault(); e.dataTransfer.dropEffect = 'copy' }
          else if (e.dataTransfer.types.includes('Files')) { e.preventDefault(); setDragOver(true) }
        }}
        onDragLeave={() => setDragOver(false)}
        onDrop={e => {
          e.preventDefault(); setDragOver(false)
          const typeId = e.dataTransfer.getData(DRAG_MIME)
          const t = typeId ? catalog.find(c => c.id === typeId) : undefined
          if (t) add(t, { x: e.clientX - 100, y: e.clientY - 20 })
          else if (e.dataTransfer.files.length) importFiles(e.dataTransfer.files)
        }}>
      {dragOver && <div className="drop-hint">Suelta aquí los STEP, STL, 3MF o resultados</div>}
      <ReactFlow
        nodes={[...frameNodes, ...cards] as Node[]} edges={edges} nodeTypes={nodeTypes} colorMode="dark"
        onNodesChange={onNodesChange} onConnect={onConnect}
        onEdgesDelete={es => run(es.map(e => ({ op: 'disconnect', to: e.target, to_port: e.targetHandle! })))}
        onSelectionChange={onSelectionChange}
        selectionOnDrag panOnDrag={[1, 2]} selectionMode={SelectionMode.Partial} multiSelectionKeyCode="Shift"
        onNodeDragStop={(_, __, dragged) => run(dragged.filter(n => n.type === 'card')
          .map(n => ({ op: 'move_node', node: n.id, x: Math.round(n.position.x), y: Math.round(n.position.y) })))}
        onNodeDoubleClick={(_, n) => n.type === 'card' && run([{ op: 'set_display', node: n.id }])}
        onPaneClick={() => setPaletteOpen(false)} onPaneContextMenu={e => e.preventDefault()}
        deleteKeyCode={['Delete', 'Backspace']} fitView fitViewOptions={{ padding: 0.25, maxZoom: 1 }} minZoom={0.15}
        proOptions={{ hideAttribution: true }}
      >
        <Background variant={BackgroundVariant.Dots} gap={22} size={1} color="#33373d" />
        <Controls position="bottom-left" showInteractive={false} style={{ bottom: 30 }} />
        <MiniMap position="bottom-right" pannable zoomable style={{ width: 150, height: 96 }}
          nodeColor={n => (n.type === 'frame' ? 'transparent' : n.selected ? '#f2a33a' : '#6b7178')} maskColor="rgba(23,25,28,.75)" />
      </ReactFlow>
      </div>
      </div>
    </div>
  )
}

export default function NodeCanvas(props: Props) {
  return <ReactFlowProvider><Canvas {...props} /></ReactFlowProvider>
}

