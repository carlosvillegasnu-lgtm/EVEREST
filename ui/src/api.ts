import type { AppState, Material, MetricDef, NodeTypeInfo, ProjectInfo, StepStatus } from './types'

async function json<T>(res: Response): Promise<T> {
  const body = await res.json().catch(() => ({}))
  if (!res.ok) throw new Error(body.error ?? res.statusText)
  return body as T
}

export type Op = Record<string, unknown> & { op: string }

export interface BuildInfo { machine: { name: string; x: number; y: number; z: number; material: string }; supports: boolean; layers: number; layer_mm: number }
export interface LayerData { index: number; count: number; z: number; contours: number[][]; hatch: number[]; support_contours: number[][]; support_hatch: number[] }

export const api = {
  catalog: () => fetch('/api/catalog').then(r => json<NodeTypeInfo[]>(r)),
  state: () => fetch('/api/state').then(r => json<AppState>(r)),
  ops: (ops: Op[]) => fetch('/api/ops', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ ops }) }).then(r => json<{ lines: string[] }>(r)),
  undo: () => fetch('/api/undo', { method: 'POST' }).then(r => json(r)),
  redo: () => fetch('/api/redo', { method: 'POST' }).then(r => json(r)),
  step: (id: string, status: StepStatus, note?: string) =>
    fetch(`/api/process/${id}`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ status, note }) }).then(r => json(r)),
  exportFile: (node: string, format: string, layer?: number) =>
    fetch(`/api/export/${node}?format=${format}${layer ? `&layer=${layer}` : ''}`, { method: 'POST' }).then(r => json<{ path: string }>(r)),
  formats: (node: string) => fetch(`/api/formats/${node}`).then(r => json<{ formats: string[] }>(r)),
  fieldInfo: (node: string) => fetch(`/api/field/${node}/info`).then(r => json<{ fields: { name: string; kind: string; min: number; max: number }[] }>(r)),
  field: async (node: string, name: string) => {
    const res = await fetch(`/api/field/${node}?name=${encodeURIComponent(name)}`)
    if (!res.ok) return null
    const buf = await res.arrayBuffer()
    const dv = new DataView(buf)
    const np = dv.getUint32(0, true), nt = dv.getUint32(4, true), hasVec = dv.getUint32(8, true) === 1
    let o = 12
    const positions = new Float32Array(buf, o, np * 3); o += np * 12
    const indices = new Uint32Array(buf, o, nt * 3); o += nt * 12
    const values = new Float32Array(buf, o, np); o += np * 4
    const vectors = hasVec ? new Float32Array(buf, o, np * 3) : null
    return { positions, indices, values, vectors }
  },
  build: (node: string) => fetch(`/api/build/${node}`).then(r => r.ok ? r.json() as Promise<BuildInfo> : null),
  layer: (node: string, i: number) => fetch(`/api/layer/${node}?i=${i}`).then(r => r.ok ? r.json() as Promise<LayerData> : null),
  stop: () => fetch('/api/stop', { method: 'POST' }),
  resume: () => fetch('/api/resume', { method: 'POST' }),
  engine: () => fetch('/api/engine').then(r => json<{ state: string; motor?: string | null; lastError?: string | null }>(r)),
  meta: () => fetch('/api/meta').then(r => json<{ materials: Material[]; metrics: MetricDef[] }>(r)),
  upstream: (node: string) => fetch(`/api/upstream/${node}`).then(r => json<{ node?: string | null }>(r)),
  projects: () => fetch('/api/projects').then(r => json<{ root: string; projects: ProjectInfo[]; examples: { name: string; about: string }[] }>(r)),
  project: (action: 'new' | 'open' | 'save_as' | 'example', name: string) =>
    fetch(`/api/projects/${action}`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ name }) }).then(r => json<{ line: string }>(r)),
  mesh: async (node: string, port?: string): Promise<{ positions: Float32Array; indices: Uint32Array; faces: Int32Array | null } | null> => {
    const res = await fetch(`/api/mesh/${node}${port ? `?port=${port}` : ''}`)
    if (!res.ok) return null
    const buf = await res.arrayBuffer()
    const dv = new DataView(buf)
    const nv = dv.getUint32(0, true), nt = dv.getUint32(4, true)
    const end = 8 + nv * 12 + nt * 12
    return {
      positions: new Float32Array(buf, 8, nv * 3), indices: new Uint32Array(buf, 8 + nv * 12, nt * 3),
      faces: buf.byteLength >= end + nt * 4 ? new Int32Array(buf, end, nt) : null,
    }
  },
}

export function fmt(value: number, unit: string): string {
  const n = value.toLocaleString('es-ES', { maximumFractionDigits: 3, useGrouping: false })
  return unit ? `${n} ${unit}` : n
}

export function fmtVolume(mm3: number): string {
  return mm3 >= 1000 ? `${(mm3 / 1000).toLocaleString('es-ES', { maximumFractionDigits: 2 })} cm³` : `${mm3.toLocaleString('es-ES', { maximumFractionDigits: 1 })} mm³`
}

export function fmtMass(g: number): string {
  return g >= 1000 ? `${(g / 1000).toLocaleString('es-ES', { maximumFractionDigits: 3 })} kg` : `${g.toLocaleString('es-ES', { maximumFractionDigits: 1 })} g`
}

/** A metric value in its unit, readable (volumes in cm³ when large, masses in kg). */
export function fmtMetric(v: number, unit: string): string {
  if (unit === 'mm³') return fmtVolume(v)
  if (unit === 'g') return fmtMass(v)
  return `${v.toLocaleString('es-ES', { maximumFractionDigits: 2, useGrouping: false })} ${unit}`
}
