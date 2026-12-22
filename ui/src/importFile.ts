// Brings a file from the user's disk into the project folder and says which node should read it:
// STEP stays an exact B-rep (read by OpenCascade in the engine), STL/3MF become voxel bodies, and results files
// from other tools (VTU, VTK, Abaqus .inp, Nastran, gmsh .msh) become a results field.

export type Imported = { path: string; nodeType: 'brep.import_step' | 'geo.import_mesh' | 'sim.import_results' }

const KIND: Record<string, Imported['nodeType']> = {
  stp: 'brep.import_step', step: 'brep.import_step',
  stl: 'geo.import_mesh', '3mf': 'geo.import_mesh',
  vtu: 'sim.import_results', vtk: 'sim.import_results', inp: 'sim.import_results', bdf: 'sim.import_results', nas: 'sim.import_results', msh: 'sim.import_results',
}

export const ACCEPT = Object.keys(KIND).map(k => '.' + k).join(',')

export async function uploadForImport(file: File, onStatus: (s: string) => void): Promise<Imported> {
  const ext = file.name.toLowerCase().split('.').pop() ?? ''
  const nodeType = KIND[ext]
  if (!nodeType) throw new Error('Formato no soportado: STEP, STL, 3MF o resultados (VTU, VTK, INP, BDF, MSH)')
  onStatus(`Subiendo ${file.name}…`)
  const form = new FormData()
  form.append('files', file, file.name)
  const r = await fetch('/api/upload', { method: 'POST', body: form })
  const body = await r.json()
  if (!r.ok) throw new Error(body.error ?? 'No se pudo subir el fichero')
  return { path: (body.paths as string[])[0], nodeType }
}
