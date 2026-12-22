import { useEffect, useState } from 'react'
import { Handle, Position, type NodeProps, type Node } from '@xyflow/react'

export type FrameData = { id: string; label: string; collapsed: boolean; count: number; summary: string;
  onRename: (label: string) => void; onToggle: () => void; onUngroup: () => void }
export type FrameNodeT = Node<FrameData, 'frame'>

/** A named block of nodes. Folded, it stands in for its nodes and their outside connections. */
export default function FrameNode({ data, selected }: NodeProps<FrameNodeT>) {
  const [label, setLabel] = useState(data.label)
  useEffect(() => setLabel(data.label), [data.label])
  return (
    <div className={`frame ${data.collapsed ? 'collapsed' : ''} ${selected ? 'selected' : ''}`}>
      <div className="frame-hd">
        <input value={label} aria-label="Nombre del bloque" className="nodrag"
          onChange={e => setLabel(e.target.value)} onBlur={() => label.trim() && label !== data.label && data.onRename(label.trim())}
          onKeyDown={e => { if (e.key === 'Enter') (e.target as HTMLInputElement).blur() }} />
        <span className="n">{data.count} nodos</span>
        <button className="nodrag" onClick={data.onToggle} title={data.collapsed ? 'Desplegar' : 'Plegar'}>{data.collapsed ? '▸' : '▾'}</button>
        <button className="nodrag" onClick={data.onUngroup} title="Deshacer el bloque (los nodos se mantienen)">×</button>
      </div>
      {data.collapsed && <div className="frame-sum">{data.summary}</div>}
      {data.collapsed && <Handle type="target" position={Position.Left} id="in" />}
      {data.collapsed && <Handle type="source" position={Position.Right} id="out" />}
    </div>
  )
}
