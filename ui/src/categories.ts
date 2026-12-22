// The families of nodes, in the order a design usually flows, each with its colour (also the stripe on its cards).
export interface CategoryInfo { name: string; color: string; description: string }

export const CATEGORIES: CategoryInfo[] = [
  { name: 'Conectores', color: '#f2a33a', description: 'Traer geometría y resultados de fuera: STEP exacto, STL, 3MF, VTU.' },
  { name: 'B-rep exacto', color: '#e2c36b', description: 'Sólidos exactos de CAD (OpenCascade): operaciones sin pérdida y exportación a STEP.' },
  { name: 'Primitivas', color: '#a3abb4', description: 'Formas básicas en vóxel para empezar a modelar.' },
  { name: 'Booleanas', color: '#c0c6ce', description: 'Unir, restar e intersecar sólidos de vóxel.' },
  { name: 'Modificadores', color: '#8fb3c9', description: 'Vaciar, desplazar la superficie, redondear.' },
  { name: 'Transformar y repetir', color: '#7fc3b6', description: 'Mover, girar, simetrías y patrones.' },
  { name: 'Superficies', color: '#c79bd8', description: 'Elegir caras de una pieza y usarlas como herramienta (corte, límite, base de una isogrid).' },
  { name: 'Lattices', color: '#6cc287', description: 'Estructuras internas: TPMS, barras, graduados y transiciones de tipo.' },
  { name: 'Isogrids y conformes', color: '#a5d46e', description: 'Nervios y lattices que siguen una superficie elegida.' },
  { name: 'Fluidos', color: '#5aa9e6', description: 'Canales y manifolds pensados para LPBF.' },
  { name: 'Análisis', color: '#e8955f', description: 'Comprobaciones de fabricación: voladizos, paredes finas.' },
  { name: 'Simulación', color: '#e5604d', description: 'Estático y modal (FEA). Sus resultados pueden gobernar lattices e isogrids.' },
  { name: 'Preparación', color: '#e0b36a', description: 'De la pieza a la máquina: ficha de máquina y material, orientación, placa, soportes, corte y rayado (CLI).' },
  { name: 'Proceso', color: '#d4a373', description: 'Lo que pasa al fabricar: simulación de proceso (deformación, tensión residual, rasqueta), acumulación de calor, calibración, predeformación y demasías de mecanizado.' },
]

const BY_NAME = new Map(CATEGORIES.map(c => [c.name, c]))
export const categoryColor = (name?: string) => (name && BY_NAME.get(name)?.color) || '#8f959c'
export const categoryOrder = (name: string) => { const i = CATEGORIES.findIndex(c => c.name === name); return i < 0 ? 99 : i }
