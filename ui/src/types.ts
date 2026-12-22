export type ParamKind = 'length' | 'angle' | 'number' | 'integer' | 'bool' | 'text'
export interface ParamDef { name: string; label: string; kind: ParamKind; default: number; min?: number | null; max?: number | null; unit: string; help?: string | null; default_text?: string | null; options?: { value: string; label: string }[] | null }
export interface PortDef { name: string; label: string; data_type: string; optional?: boolean }
export interface NodeTypeInfo { id: string; label: string; category: string; description: string; group?: string; params: ParamDef[]; inputs: PortDef[]; outputs: PortDef[] }

export interface NodeInstance { id: string; type: string; label?: string; group?: string; params: Record<string, number>; texts?: Record<string, string>; x: number; y: number }
export interface Link { from_node: string; from_port: string; to_node: string; to_port: string }
export interface Frame { id: string; label: string; nodes: string[]; collapsed: boolean }
export interface DesignGraph { nodes: NodeInstance[]; links: Link[]; frames?: Frame[]; requirements?: Requirement[]; display?: string; settings: Record<string, string> }

export type NodeStatus = 'computed' | 'cached' | 'incomplete' | 'error'
export interface NodeResult { node: string; key: string; status: NodeStatus; ms: number; metrics: Record<string, number>; error?: string | null }
export interface EvalReport { revision: number; nodes: NodeResult[]; total_ms: number; computed: number; cached: number }

export type StepStatus = 'pending' | 'in_progress' | 'ok' | 'fail'
export interface ProcessStep { id: string; name: string; description: string; status: StepStatus; note?: string; has_graph: boolean; parent?: string | null }
export interface LogEntry { time: string; actor: 'user' | 'sherpa' | string; summary: string; kind?: 'action' | 'message' }

export interface Material { id: string; name: string; density: number; process: string }
export interface MetricDef { id: string; label: string; unit: string }
export interface Requirement { id: string; name: string; node: string; metric: string; criterion: '<=' | '>=' | '='; value: number; tolerance: number }
export interface RequirementResult { id: string; name: string; node: string; metric: string; criterion: string; target: number; actual?: number | null; pass?: boolean | null; unit: string; problem?: string | null }
export interface ProjectInfo { name: string; modified: string; current: boolean }

export interface AppState {
  project: string; material: Material; requirements: RequirementResult[]
  revision: number; stopped?: boolean; graph: DesignGraph; process: { steps: ProcessStep[] }; report?: EvalReport | null
  evaluating: boolean; progress?: { index: number; total: number; node: string; elapsed_ms: number } | null; log: LogEntry[]; can_undo: boolean; can_redo: boolean; folder: string
}
