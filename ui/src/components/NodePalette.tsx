import { useMemo, useState } from 'react'
import type { NodeTypeInfo } from '../types'
import { CATEGORIES, categoryColor, categoryOrder } from '../categories'

interface Props { catalog: NodeTypeInfo[]; onAdd: (t: NodeTypeInfo) => void; open: boolean; onToggle: () => void }

export const DRAG_MIME = 'application/x-everest-node'

/**
 * Every node type, grouped by family with its colour. Click adds the node in the middle of the view; dragging drops it
 * where you let go. The panel at the bottom explains the node under the pointer.
 */
export default function NodePalette({ catalog, onAdd, open, onToggle }: Props) {
  const [q, setQ] = useState('')
  const [shut, setShut] = useState<Set<string>>(() => new Set(JSON.parse(localStorage.getItem('paletteShut') ?? '[]')))
  const [hover, setHover] = useState<NodeTypeInfo | null>(null)
  const groups = useMemo(() => {
    const needle = q.trim().toLowerCase()
    const g = new Map<string, NodeTypeInfo[]>()
    for (const t of catalog) {
      if (needle && !`${t.label} ${t.description} ${t.category}`.toLowerCase().includes(needle)) continue
      if (!g.has(t.category)) g.set(t.category, [])
      g.get(t.category)!.push(t)
    }
    return [...g.entries()].sort((a, b) => categoryOrder(a[0]) - categoryOrder(b[0]))
  }, [catalog, q])
  const toggle = (c: string) => setShut(s => {
    const n = new Set(s); if (n.has(c)) n.delete(c); else n.add(c)
    localStorage.setItem('paletteShut', JSON.stringify([...n])); return n
  })

  if (!open) return (
    <button className="palette-rail" onClick={onToggle} title="Mostrar los nodos" aria-label="Mostrar los nodos">
      <span>Nodos</span>
    </button>
  )
  return (
    <aside className="node-palette" aria-label="Nodos">
      <div className="np-head">
        <input className="input" placeholder="Buscar nodo…" value={q} onChange={e => setQ(e.target.value)} aria-label="Buscar nodo" />
        <button className="btn ghost small" onClick={onToggle} title="Ocultar el panel" aria-label="Ocultar el panel">«</button>
      </div>
      <div className="np-list">
        {groups.map(([cat, ts]) => {
          const info = CATEGORIES.find(c => c.name === cat)
          const closed = shut.has(cat) && !q
          return (
            <section key={cat} style={{ ['--cat' as string]: categoryColor(cat) }}>
              <button className="np-cat" onClick={() => toggle(cat)} aria-expanded={!closed} title={info?.description}>
                <i />{cat}<span className="n">{ts.length}</span><span className="chev">{closed ? '▸' : '▾'}</span>
              </button>
              {!closed && ts.map(t => (
                <button key={t.id} className="np-item" draggable
                  onDragStart={e => { e.dataTransfer.setData(DRAG_MIME, t.id); e.dataTransfer.effectAllowed = 'copy' }}
                  onClick={() => onAdd(t)} onMouseEnter={() => setHover(t)} onFocus={() => setHover(t)}>
                  {t.label}
                </button>
              ))}
            </section>
          )
        })}
        {groups.length === 0 && <p className="np-none">Ningún nodo coincide con «{q}».</p>}
      </div>
      <div className="np-info" style={{ ['--cat' as string]: categoryColor(hover?.category) }}>
        {hover ? (<><b>{hover.label}</b><p>{hover.description}</p></>)
          : <p>Pasa el ratón por un nodo para ver qué hace. Clic lo añade; también puedes arrastrarlo al lienzo.</p>}
      </div>
    </aside>
  )
}
