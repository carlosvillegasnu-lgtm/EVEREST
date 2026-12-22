import { useEffect, useRef, useState } from 'react'
import * as THREE from 'three'
import { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js'
import { toCreasedNormals } from 'three/examples/jsm/utils/BufferGeometryUtils.js'
import { api, fmtVolume, type BuildInfo, type LayerData, type Op } from '../api'
import type { DesignGraph, NodeResult, NodeTypeInfo } from '../types'

interface Props { node?: string; result?: NodeResult; graph: DesignGraph; types: Record<string, NodeTypeInfo>; results: Record<string, NodeResult>; run: (ops: Op[]) => void }

type Three = {
  renderer: THREE.WebGLRenderer; scene: THREE.Scene; camera: THREE.PerspectiveCamera; controls: OrbitControls
  grid: THREE.GridHelper; mesh?: THREE.Mesh; ghost?: THREE.Mesh; patch?: THREE.Mesh; marks?: THREE.Group
  plate?: THREE.Group; layer?: THREE.Group
  tick?: (seconds: number) => void
}

const AMBER = 0xf2a33a
const METAL = 0xc9c6c0, OVER = new THREE.Color(0xe5604d), FINE = new THREE.Color(0xc9c6c0)
const PART = new THREE.Color(0xc9c6c0), SUPPORT = new THREE.Color(0xb8894a)
/** Output types the viewer can draw, in the order it prefers them. */
const DRAWABLE = ['layers', 'build', 'solid', 'brep', 'part', 'surface', 'field']

/**
 * Mesh for display with proper shading. Normals are averaged across neighbouring triangles that turn less than the
 * crease angle, so curved and flat areas look smooth (no faceting from the voxel surface) and real edges stay sharp.
 * The result is non-indexed (each triangle owns its corners), which the overhang map also needs.
 */
function build(m: { positions: Float32Array; indices: Uint32Array; faces?: Int32Array | null }, smooth = !m.faces) {
  const geo = new THREE.BufferGeometry()
  // exact STEP surfaces (they come with face numbers) are shown as they are; voxel surfaces get the display smoothing
  geo.setAttribute('position', new THREE.BufferAttribute(smooth ? taubin(m.positions, m.indices) : new Float32Array(m.positions), 3))
  geo.setIndex(new THREE.BufferAttribute(m.indices, 1))
  const out = toCreasedNormals(geo, (35 * Math.PI) / 180)
  geo.dispose()
  out.computeBoundingBox()
  return out
}

/**
 * Taubin smoothing for display only (λ = 0.5, μ = −0.53, three passes): removes the ripple a voxel surface carries in
 * its normals without shrinking the part. Vertices move a small fraction of a voxel; measurements and exports use the
 * real geometry, not this.
 */
function taubin(src: Float32Array, idx: Uint32Array): Float32Array {
  const n = src.length / 3
  if (n < 4 || idx.length / 3 > 4_000_000) return new Float32Array(src)
  // neighbour lists (compressed) from the triangle edges
  const deg = new Uint32Array(n)
  for (let k = 0; k < idx.length; k++) deg[idx[k]] += 2
  const start = new Uint32Array(n + 1)
  for (let i = 0; i < n; i++) start[i + 1] = start[i] + deg[i]
  const nb = new Uint32Array(start[n]); const fill = start.slice(0, n)
  for (let k = 0; k < idx.length; k += 3) {
    const a = idx[k], b = idx[k + 1], c = idx[k + 2]
    nb[fill[a]++] = b; nb[fill[a]++] = c; nb[fill[b]++] = a; nb[fill[b]++] = c; nb[fill[c]++] = a; nb[fill[c]++] = b
  }
  let p = new Float32Array(src), q = new Float32Array(src.length)
  const step = (f: number) => {
    for (let i = 0; i < n; i++) {
      const s0 = start[i], s1 = start[i + 1]
      if (s1 === s0) { q[3 * i] = p[3 * i]; q[3 * i + 1] = p[3 * i + 1]; q[3 * i + 2] = p[3 * i + 2]; continue }
      let x = 0, y = 0, z = 0
      for (let k = s0; k < s1; k++) { const j = nb[k]; x += p[3 * j]; y += p[3 * j + 1]; z += p[3 * j + 2] }
      const inv = 1 / (s1 - s0)
      q[3 * i] = p[3 * i] + f * (x * inv - p[3 * i])
      q[3 * i + 1] = p[3 * i + 1] + f * (y * inv - p[3 * i + 1])
      q[3 * i + 2] = p[3 * i + 2] + f * (z * inv - p[3 * i + 2])
    }
    const t = p; p = q; q = t
  }
  for (let it = 0; it < 3; it++) { step(0.5); step(-0.53) }
  return p
}

/** A build: parts in metal, supports in a warm tan (group of each triangle from the mesh). */
function paintGroups(geo: THREE.BufferGeometry, groups: Int32Array) {
  const pos = geo.getAttribute('position') as THREE.BufferAttribute
  const colors = new Float32Array(pos.count * 3)
  for (let k = 0; k < pos.count / 3; k++) {
    const c = groups[k] === 1 ? SUPPORT : PART
    for (let v = 0; v < 3; v++) c.toArray(colors, (3 * k + v) * 3)
  }
  geo.setAttribute('color', new THREE.BufferAttribute(colors, 3))
}

/** Colours faces that look down more steeply than the critical angle (and are not on the plate) in red. */
function paintOverhang(geo: THREE.BufferGeometry, angleDeg: number | null) {
  const pos = geo.getAttribute('position') as THREE.BufferAttribute
  const n = pos.count, colors = new Float32Array(n * 3)
  const a = new THREE.Vector3(), b = new THREE.Vector3(), c = new THREE.Vector3(), nn = new THREE.Vector3()
  const zmin = geo.boundingBox!.min.z, size = geo.boundingBox!.getSize(new THREE.Vector3()).length()
  const tol = Math.max(size * 0.002, 0.05), lim = angleDeg === null ? 2 : Math.cos(angleDeg * Math.PI / 180)
  for (let i = 0; i < n; i += 3) {
    a.fromBufferAttribute(pos, i); b.fromBufferAttribute(pos, i + 1); c.fromBufferAttribute(pos, i + 2)
    nn.subVectors(b, a).cross(c.clone().sub(a)).normalize()
    const over = -nn.z > lim && Math.max(a.z, b.z, c.z) > zmin + tol
    const col = over ? OVER : FINE
    for (let k = 0; k < 3; k++) col.toArray(colors, (i + k) * 3)
  }
  geo.setAttribute('color', new THREE.BufferAttribute(colors, 3))
}

export default function Viewer({ node, result, graph, types, results, run }: Props) {
  const [port, setPort] = useState<string>('')
  const host = useRef<HTMLDivElement>(null)
  const three = useRef<Three | null>(null)
  const fittedFor = useRef<string | undefined>(undefined)
  const [loading, setLoading] = useState(false)
  const [overhangOn, setOverhangOn] = useState(() => localStorage.getItem('overhangOn') === '1')
  useEffect(() => { localStorage.setItem('overhangOn', overhangOn ? '1' : '0') }, [overhangOn])

  useEffect(() => {
    const el = host.current!
    const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true, preserveDrawingBuffer: true })
    renderer.localClippingEnabled = true
    renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2))
    el.appendChild(renderer.domElement)
    const scene = new THREE.Scene()
    const camera = new THREE.PerspectiveCamera(40, 1, 0.1, 100000)
    camera.up.set(0, 0, 1)
    camera.position.set(90, -110, 80)
    const controls = new OrbitControls(camera, renderer.domElement)
    controls.enableDamping = true
    scene.add(new THREE.HemisphereLight(0xf3efe6, 0x17191c, 1.1))
    const key = new THREE.DirectionalLight(0xffffff, 1.6); key.position.set(1, -1.5, 2); scene.add(key)
    const rim = new THREE.DirectionalLight(0xf2a33a, 0.35); rim.position.set(-2, 1, 0.5); scene.add(rim)
    const grid = new THREE.GridHelper(200, 20, 0x4a5059, 0x2b2f35)
    grid.rotation.x = Math.PI / 2
    scene.add(grid)
    const axes = new THREE.AxesHelper(14); axes.setColors(new THREE.Color(0xb3664f), new THREE.Color(0x6f9a72), new THREE.Color(0xf2a33a)); scene.add(axes)
    three.current = { renderer, scene, camera, controls, grid }
    const resize = () => {
      const w = el.clientWidth, h = el.clientHeight
      renderer.setSize(w, h, false); camera.aspect = w / Math.max(h, 1); camera.updateProjectionMatrix()
    }
    const ro = new ResizeObserver(resize); ro.observe(el); resize()
    let raf = 0
    const loop = () => { controls.update(); three.current?.tick?.(performance.now() / 1000); renderer.render(scene, camera); raf = requestAnimationFrame(loop) }
    loop()
    return () => { cancelAnimationFrame(raf); ro.disconnect(); renderer.dispose(); el.removeChild(renderer.domElement) }
  }, [])

  const inst = graph.nodes.find(n => n.id === node)
  const kind = inst?.type
  const isOverhang = kind === 'ana.overhang', isThin = kind === 'ana.thin_walls', isSurface = kind === 'sel.surface'
  const isManifold = kind === 'fl.manifold'
  // several things to look at (a manifold's body and fluid, a predeformed part and its results…): a switch picks the port
  const viewPorts = (kind ? types[kind]?.outputs ?? [] : []).filter(o => DRAWABLE.includes(o.data_type))
  const chosen = viewPorts.find(o => o.name === port) ?? [...viewPorts].sort((a, b) => DRAWABLE.indexOf(a.data_type) - DRAWABLE.indexOf(b.data_type))[0]
  const portParam = viewPorts.length > 1 && chosen ? chosen.name : undefined
  const isField = chosen?.data_type === 'field'
  const isBuild = chosen?.data_type === 'build' || chosen?.data_type === 'layers'
  const isLayers = chosen?.data_type === 'layers'
  const isPrep = !!kind && (types[kind]?.outputs ?? []).some(o => ['build', 'layers', 'machine'].includes(o.data_type))
  const picking = isSurface && (inst?.texts?.mode ?? 'visor') === 'visor'
  const upstream = inst ? graph.links.find(l => l.to_node === inst.id && l.to_port === 'in')?.from_node : undefined
  const upResult = upstream ? results[upstream] : undefined
  const ok = (r?: NodeResult) => r && (r.status === 'computed' || r.status === 'cached')
  const ready = ok(result)
  // What to draw: analysis nodes show the part they analyse
  const mainNode = isOverhang || isSurface ? upstream : node
  const mainKey = isField ? undefined : isOverhang ? (ok(upResult) && ready ? upResult!.key : undefined)
    : isSurface ? (ok(upResult) ? upResult!.key : undefined)
    : ready ? result!.key + (portParam ?? '') : undefined
  const patchKey = isSurface && ready ? result!.key : undefined
  const ghostKey = isThin && ok(upResult) ? upResult!.key : undefined
  const thinEmpty = isThin && (result?.metrics.thin_volume_mm3 ?? 0) === 0
  const angle = isOverhang ? (inst!.params.angle ?? 45) : overhangOn ? 45 : null

  useEffect(() => {
    const t = three.current
    if (!t) return
    const drop = (m?: THREE.Mesh) => { if (m) { t.scene.remove(m); m.geometry.dispose(); (m.material as THREE.Material).dispose() } }
    // A different node: clear the old picture right away instead of showing it while the new mesh loads
    if (fittedFor.current !== node || !mainNode || !mainKey || thinEmpty) { drop(t.mesh); t.mesh = undefined }
    if (fittedFor.current !== node) { drop(t.ghost); t.ghost = undefined }
    if (!ghostKey) { drop(t.ghost); t.ghost = undefined }
    let cancelled = false
    const jobs: Promise<void>[] = []
    setLoading(true)
    if (!patchKey) { drop(t.patch); t.patch = undefined }
    if (patchKey && node) jobs.push(api.mesh(node).then(m => {
      if (cancelled || !m) return
      const geo = build(m)
      drop(t.patch)
      // the selection sits a hair above the part so it is not hidden by it
      t.patch = new THREE.Mesh(geo, new THREE.MeshStandardMaterial({ color: AMBER, emissive: AMBER, emissiveIntensity: 0.25, roughness: 0.6, side: THREE.DoubleSide, polygonOffset: true, polygonOffsetFactor: -2, polygonOffsetUnits: -2 }))
      t.scene.add(t.patch)
    }))
    if (mainNode && mainKey && !thinEmpty) jobs.push(api.mesh(mainNode, portParam).then(m => {
      if (cancelled || !m) return
      const geo = build(m, isBuild || !m.faces)
      const groups = isBuild && m.faces
      if (groups) paintGroups(geo, m.faces!)
      else if (angle !== null) paintOverhang(geo, angle)
      drop(t.mesh)
      const colored = groups || (angle !== null && !isThin)
      const mat = new THREE.MeshStandardMaterial({ color: isThin ? 0xe5604d : colored ? 0xffffff : METAL, vertexColors: !!colored, metalness: 0.55, roughness: 0.4, side: THREE.DoubleSide })
      t.mesh = new THREE.Mesh(geo, mat)
      t.mesh.userData.faces = isBuild ? null : m.faces ?? null
      t.scene.add(t.mesh)
    }))
    if (ghostKey && upstream) jobs.push(api.mesh(upstream).then(m => {
      if (cancelled || !m) return
      const geo = build(m)
      drop(t.ghost)
      t.ghost = new THREE.Mesh(geo, new THREE.MeshStandardMaterial({ color: METAL, transparent: true, opacity: 0.18, depthWrite: false, side: THREE.DoubleSide }))
      t.scene.add(t.ghost)
    }))
    Promise.all(jobs).then(() => {
      if (cancelled) return
      const ref = t.ghost ?? t.mesh
      if (ref && fittedFor.current !== node) {
        fittedFor.current = node
        const box = ref.geometry.boundingBox!, c = box.getCenter(new THREE.Vector3()), size = box.getSize(new THREE.Vector3()).length()
        t.controls.target.copy(c)
        t.camera.position.copy(c).add(new THREE.Vector3(0.75, -0.95, 0.7).multiplyScalar(size * 1.1))
        t.grid.scale.setScalar(Math.max(size / 120, 0.25))
        t.grid.position.set(c.x, c.y, box.min.z)
      }
    }).finally(() => !cancelled && setLoading(false))
    return () => { cancelled = true }
  }, [node, mainNode, mainKey, ghostKey, patchKey, angle, isThin, thinEmpty, upstream, isBuild, portParam])

  // Picking faces for a «Seleccionar superficie» node. Hover highlights what a click would take; a click adds it, a
  // click on something already selected removes it. With a STEP the unit is the exact face; on voxel geometry it is the
  // smooth region around the point (grown by the node).
  const seedsText = inst?.texts?.seeds ?? ''
  const [hoverInfo, setHoverInfo] = useState<string | null>(null)
  useEffect(() => {
    const t = three.current
    if (!t || !picking || !node) return
    const el = t.renderer.domElement
    const ray = new THREE.Raycaster()
    let down: { x: number; y: number } | null = null
    let hover: THREE.Mesh | null = null
    let hoverFace = -2
    let raf = 0
    const seeds = () => seedsText.split(';').map(p => p.split(',').map(Number)).filter(n => n.length === 3 && !n.some(isNaN))
    const faceIndex = () => {
      // triangles of each face, built once per mesh
      const m = t.mesh
      if (!m || !m.userData.faces) return null
      if (!m.userData.byFace) {
        const byFace = new Map<number, number[]>()
        ;(m.userData.faces as Int32Array).forEach((f, k) => { if (!byFace.has(f)) byFace.set(f, []); byFace.get(f)!.push(k) })
        m.userData.byFace = byFace
      }
      return m.userData.byFace as Map<number, number[]>
    }
    const hit = (e: PointerEvent | MouseEvent) => {
      if (!t.mesh) return null
      const r = el.getBoundingClientRect()
      ray.setFromCamera(new THREE.Vector2(((e.clientX - r.left) / r.width) * 2 - 1, -((e.clientY - r.top) / r.height) * 2 + 1), t.camera)
      return ray.intersectObject(t.mesh, false)[0] ?? null
    }
    /** Face of the triangle nearest to a point (to know which face each stored point selects). */
    const faceOfPoint = (p: number[]) => {
      const m = t.mesh!, pos = m.geometry.getAttribute('position') as THREE.BufferAttribute, faces = m.userData.faces as Int32Array
      let best = -1, bd = Infinity
      for (let k = 0; k < faces.length; k++) {
        const x = (pos.getX(3 * k) + pos.getX(3 * k + 1) + pos.getX(3 * k + 2)) / 3 - p[0]
        const y = (pos.getY(3 * k) + pos.getY(3 * k + 1) + pos.getY(3 * k + 2)) / 3 - p[1]
        const z = (pos.getZ(3 * k) + pos.getZ(3 * k + 1) + pos.getZ(3 * k + 2)) / 3 - p[2]
        const d = x * x + y * y + z * z
        if (d < bd) { bd = d; best = faces[k] }
      }
      return best
    }
    const clearHover = () => {
      if (hover) { t.scene.remove(hover); hover.geometry.dispose(); (hover.material as THREE.Material).dispose(); hover = null }
      hoverFace = -2
    }
    const showHover = (e: PointerEvent) => {
      const h = hit(e)
      const byFace = faceIndex()
      if (!h) { clearHover(); setHoverInfo(null); return }
      if (byFace) {
        const f = (t.mesh!.userData.faces as Int32Array)[h.faceIndex ?? 0]
        if (f === hoverFace) return
        clearHover(); hoverFace = f
        const src = t.mesh!.geometry.getAttribute('position') as THREE.BufferAttribute
        const tris = byFace.get(f) ?? []
        const arr = new Float32Array(tris.length * 9)
        tris.forEach((k, j) => { for (let c = 0; c < 9; c++) arr[9 * j + c] = (src.array as Float32Array)[9 * k + c] })
        const g = new THREE.BufferGeometry(); g.setAttribute('position', new THREE.BufferAttribute(arr, 3))
        hover = new THREE.Mesh(g, new THREE.MeshBasicMaterial({ color: 0xffd38a, transparent: true, opacity: 0.55, depthWrite: false, side: THREE.DoubleSide, polygonOffset: true, polygonOffsetFactor: -4, polygonOffsetUnits: -4 }))
        t.scene.add(hover)
        const selected = seeds().some(p => faceOfPoint(p) === f)
        setHoverInfo(selected ? `Cara ${f}: clic para quitarla` : `Cara ${f}: clic para añadirla`)
      } else {
        const onPatch = t.patch ? ray.intersectObject(t.patch, false).length > 0 : false
        setHoverInfo(onPatch ? 'Clic para quitar esta zona' : 'Clic para añadir la zona lisa alrededor del punto')
      }
    }
    const onMove = (e: PointerEvent) => {
      if (e.buttons) return // orbiting: no hover work
      cancelAnimationFrame(raf); raf = requestAnimationFrame(() => showHover(e))
    }
    const onDown = (e: PointerEvent) => { down = { x: e.clientX, y: e.clientY } }
    const onUp = (e: PointerEvent) => {
      if (!down || Math.hypot(e.clientX - down.x, e.clientY - down.y) > 4 || e.button !== 0) { down = null; return }
      down = null
      const h = hit(e)
      if (!h) return
      const p = h.point
      const list = seeds()
      const fmt = (n: number[]) => `${n[0].toFixed(2)}, ${n[1].toFixed(2)}, ${n[2].toFixed(2)}`
      let next: number[][]
      if (faceIndex()) {
        const f = (t.mesh!.userData.faces as Int32Array)[h.faceIndex ?? 0]
        const on = list.filter(q => faceOfPoint(q) === f)
        next = on.length ? list.filter(q => !on.includes(q)) : [...list, [p.x, p.y, p.z]]
      } else {
        const onPatch = t.patch ? ray.intersectObject(t.patch, false).length > 0 : false
        if (onPatch && list.length) {
          // remove the stored point closest to where the user clicked
          let bi = 0, bd = Infinity
          list.forEach((q, k) => { const d = (q[0] - p.x) ** 2 + (q[1] - p.y) ** 2 + (q[2] - p.z) ** 2; if (d < bd) { bd = d; bi = k } })
          next = list.filter((_, k) => k !== bi)
        } else next = [...list, [p.x, p.y, p.z]]
      }
      clearHover()
      run([{ op: 'set_params', node, params: { seeds: next.map(fmt).join('; ') } }])
    }
    const onLeave = () => { clearHover(); setHoverInfo(null) }
    el.addEventListener('pointermove', onMove); el.addEventListener('pointerdown', onDown); el.addEventListener('pointerup', onUp); el.addEventListener('pointerleave', onLeave)
    el.style.cursor = 'pointer'
    return () => {
      cancelAnimationFrame(raf); clearHover()
      el.removeEventListener('pointermove', onMove); el.removeEventListener('pointerdown', onDown); el.removeEventListener('pointerup', onUp); el.removeEventListener('pointerleave', onLeave)
      el.style.cursor = ''
    }
  }, [picking, node, seedsText, run, mainKey, loading])

  // Markers on the picked points
  useEffect(() => {
    const t = three.current
    if (!t) return
    if (t.marks) { t.scene.remove(t.marks); t.marks.traverse(o => { if (o instanceof THREE.Mesh) { o.geometry.dispose(); (o.material as THREE.Material).dispose() } }) ; t.marks = undefined }
    if (!isSurface || !inst?.texts?.seeds || !t.mesh) return
    const size = t.mesh.geometry.boundingBox!.getSize(new THREE.Vector3()).length()
    const g = new THREE.Group()
    for (const part of inst.texts.seeds.split(';')) {
      const n = part.split(',').map(Number)
      if (n.length !== 3 || n.some(isNaN)) continue
      const s = new THREE.Mesh(new THREE.SphereGeometry(size * 0.008, 12, 8), new THREE.MeshBasicMaterial({ color: 0xffffff }))
      s.position.set(n[0], n[1], n[2]); g.add(s)
    }
    t.marks = g; t.scene.add(g)
  }, [isSurface, inst?.texts?.seeds, mainKey, loading])

  // ---------- build plate of the machine, and the layer preview ----------
  const [plateInfo, setPlateInfo] = useState<BuildInfo | null>(null)
  const plateKey = isPrep && ready ? result!.key : undefined
  useEffect(() => {
    if (!plateKey || !node) { setPlateInfo(null); return }
    api.build(node).then(setPlateInfo).catch(() => setPlateInfo(null))
  }, [plateKey, node])
  useEffect(() => {
    const t = three.current
    if (!t) return
    if (t.plate) { t.scene.remove(t.plate); t.plate.traverse(o => { if ((o as THREE.Mesh).geometry) { (o as THREE.Mesh).geometry.dispose(); ((o as THREE.Mesh).material as THREE.Material).dispose() } }); t.plate = undefined }
    t.grid.visible = !plateInfo
    if (!plateInfo) return
    const { x, y, z } = plateInfo.machine
    const g = new THREE.Group()
    const slab = new THREE.Mesh(new THREE.BoxGeometry(x, y, Math.max(2, x / 60)), new THREE.MeshStandardMaterial({ color: 0x3a3f46, metalness: 0.6, roughness: 0.55 }))
    slab.position.set(x / 2, y / 2, -Math.max(2, x / 60) / 2 - 0.02)
    g.add(slab)
    const vol = new THREE.LineSegments(new THREE.EdgesGeometry(new THREE.BoxGeometry(x, y, z)), new THREE.LineBasicMaterial({ color: 0x6b7480, transparent: true, opacity: 0.45 }))
    vol.position.set(x / 2, y / 2, z / 2)
    g.add(vol)
    const plateGrid = new THREE.GridHelper(Math.max(x, y), Math.round(Math.max(x, y) / 10), 0x59616b, 0x474d55)
    plateGrid.rotation.x = Math.PI / 2; plateGrid.position.set(x / 2, y / 2, 0.01)
    ;(plateGrid.material as THREE.Material).transparent = true; (plateGrid.material as THREE.Material).opacity = 0.5
    g.add(plateGrid)
    t.plate = g; t.scene.add(g)
    // a machine alone: frame the whole plate
    if (kind === 'proc.machine' && fittedFor.current !== node) {
      fittedFor.current = node
      const c = new THREE.Vector3(x / 2, y / 2, z / 4), size = Math.hypot(x, y, z / 2)
      t.controls.target.copy(c)
      t.camera.position.copy(c).add(new THREE.Vector3(0.75, -0.95, 0.7).multiplyScalar(size * 0.9))
    }
  }, [plateInfo, kind, node])

  const [layerIdx, setLayerIdx] = useState(0)
  const [layer, setLayer] = useState<LayerData | null>(null)
  const layersKey = isLayers && ready ? result!.key : undefined
  // a new stack: start a third of the way up, where there usually is part (layer 1 is only supports)
  const startedFor = useRef<string | undefined>(undefined)
  useEffect(() => {
    if (!layersKey || !node || startedFor.current === node) return
    startedFor.current = node
    api.build(node).then(b => { if (b?.layers) setLayerIdx(Math.floor(b.layers / 3)) })
  }, [layersKey, node])
  useEffect(() => {
    if (!layersKey || !node) { setLayer(null); return }
    let cancelled = false
    const id = window.setTimeout(() => api.layer(node, layerIdx).then(l => { if (!cancelled) setLayer(l) }), 40)
    return () => { cancelled = true; clearTimeout(id) }
  }, [layersKey, node, layerIdx])
  useEffect(() => {
    const t = three.current
    if (!t) return
    if (t.layer) { t.scene.remove(t.layer); t.layer.traverse(o => { if ((o as THREE.LineSegments).geometry) { (o as THREE.LineSegments).geometry.dispose(); ((o as THREE.LineSegments).material as THREE.Material).dispose() } }); t.layer = undefined }
    const clip: THREE.Plane[] = []
    if (layer && isLayers) {
      const z = layer.z + 0.01
      const g = new THREE.Group()
      const segs = (arr: number[], color: number, opacity = 1) => {
        if (!arr.length) return
        const p = new Float32Array(arr.length / 2 * 3)
        for (let k = 0; k < arr.length / 2; k++) { p[3 * k] = arr[2 * k]; p[3 * k + 1] = arr[2 * k + 1]; p[3 * k + 2] = z }
        const geo = new THREE.BufferGeometry(); geo.setAttribute('position', new THREE.BufferAttribute(p, 3))
        g.add(new THREE.LineSegments(geo, new THREE.LineBasicMaterial({ color, transparent: opacity < 1, opacity })))
      }
      const polys = (list: number[][]) => {
        const out: number[] = []
        for (const pl of list) for (let k = 0; k + 3 < pl.length; k += 2) out.push(pl[k], pl[k + 1], pl[k + 2], pl[k + 3])
        return out
      }
      segs(layer.hatch, 0x5aa9e6, 0.85)
      segs(layer.support_hatch, 0xb8894a)
      segs(polys(layer.support_contours), 0xb8894a)
      segs(polys(layer.contours), 0xf2a33a)
      t.layer = g; t.scene.add(g)
      clip.push(new THREE.Plane(new THREE.Vector3(0, 0, -1), layer.z))
    }
    if (t.mesh && isBuild) { const mat = t.mesh.material as THREE.Material; mat.clippingPlanes = clip; mat.needsUpdate = true }
  }, [layer, isLayers, isBuild, loading])

  const m = result?.metrics
  const pct = (v?: number) => v?.toLocaleString('es-ES', { maximumFractionDigits: 1 })
  // ---------- results fields: colour map, deformed shape, mode animation ----------
  const [fields, setFields] = useState<{ name: string; kind: string; min: number; max: number }[]>([])
  const [fieldName, setFieldName] = useState<string>('')
  const [deform, setDeform] = useState(true)
  const [range, setRange] = useState<{ min: number; max: number } | null>(null)
  const fieldKey = isField && ready ? result!.key : undefined
  useEffect(() => {
    if (!fieldKey || !node) { setFields([]); return }
    api.fieldInfo(node).then(r => {
      setFields(r.fields)
      setFieldName(cur => r.fields.some(f => f.name === cur) ? cur
        : (['von_mises', 'desplazamiento_final', 'acumulacion_calor', 'modo_1'].map(n => r.fields.find(f => f.name === n)).find(Boolean) ?? r.fields.find(f => f.kind === 'escalar') ?? r.fields[0])?.name ?? '')
    }).catch(() => setFields([]))
  }, [fieldKey, node])
  const modeVector = /^modo_\d+$/.test(fieldName)
  useEffect(() => {
    const t = three.current
    if (!t) return
    if (!fieldKey || !node || !fieldName) { if (isField) { t.tick = undefined } return }
    let cancelled = false
    setLoading(true)
    api.field(node, fieldName).then(f => {
      if (cancelled || !f) return
      const geo = new THREE.BufferGeometry()
      const base = new Float32Array(f.positions)
      geo.setAttribute('position', new THREE.BufferAttribute(new Float32Array(base), 3))
      geo.setIndex(new THREE.BufferAttribute(f.indices, 1))
      let lo = Infinity, hi = -Infinity
      for (const v of f.values) { if (v < lo) lo = v; if (v > hi) hi = v }
      if (!(hi > lo)) hi = lo + 1
      const colors = new Float32Array(f.values.length * 3)
      f.values.forEach((v, k) => { const c = turbo((v - lo) / (hi - lo)); colors[3 * k] = c[0]; colors[3 * k + 1] = c[1]; colors[3 * k + 2] = c[2] })
      geo.setAttribute('color', new THREE.BufferAttribute(colors, 3))
      geo.computeBoundingBox()
      const size = geo.boundingBox!.getSize(new THREE.Vector3()).length()
      let maxv = 0
      if (f.vectors) for (let k = 0; k < f.vectors.length; k += 3) maxv = Math.max(maxv, Math.hypot(f.vectors[k], f.vectors[k + 1], f.vectors[k + 2]))
      // exaggerate so the largest displacement shows as 6 % of the part
      const scale = f.vectors && maxv > 0 ? 0.06 * size / maxv : 0
      const pos = geo.getAttribute('position') as THREE.BufferAttribute
      const apply = (s: number) => {
        if (!f.vectors) return
        const arr = pos.array as Float32Array
        for (let k = 0; k < arr.length; k++) arr[k] = base[k] + s * f.vectors[k]
        pos.needsUpdate = true
        geo.computeVertexNormals()
      }
      if (deform && f.vectors) apply(scale)
      geo.computeVertexNormals()
      if (t.mesh) { t.scene.remove(t.mesh); t.mesh.geometry.dispose(); (t.mesh.material as THREE.Material).dispose() }
      t.mesh = new THREE.Mesh(geo, new THREE.MeshStandardMaterial({ vertexColors: true, metalness: 0.1, roughness: 0.75, side: THREE.DoubleSide }))
      t.scene.add(t.mesh)
      t.tick = deform && f.vectors && /^modo_\d+$/.test(fieldName) ? (sec => apply(scale * Math.sin(sec * 2 * Math.PI * 0.8))) : undefined
      setRange({ min: lo, max: hi })
      if (fittedFor.current !== node) {
        fittedFor.current = node
        const box = geo.boundingBox!, c = box.getCenter(new THREE.Vector3())
        t.controls.target.copy(c)
        t.camera.position.copy(c).add(new THREE.Vector3(0.75, -0.95, 0.7).multiplyScalar(size * 1.1))
        t.grid.scale.setScalar(Math.max(size / 120, 0.25))
        t.grid.position.set(c.x, c.y, box.min.z)
      }
    }).finally(() => !cancelled && setLoading(false))
    return () => { cancelled = true; if (three.current) three.current.tick = undefined }
  }, [fieldKey, node, fieldName, deform])

  // Section view: a plane through the middle of the part cuts what is shown, to see lattices and channels inside
  const [section, setSection] = useState<'no' | 'x' | 'y' | 'z'>('no')
  useEffect(() => {
    const t = three.current
    if (!t) return
    const target = t.mesh ?? t.ghost
    const planes: THREE.Plane[] = []
    if (section !== 'no' && target) {
      target.geometry.computeBoundingBox()
      const c = target.geometry.boundingBox!.getCenter(new THREE.Vector3())
      // keep the half away from the default camera (+X, −Y, above) so the cut faces the viewer
      const n = section === 'x' ? new THREE.Vector3(-1, 0, 0) : section === 'y' ? new THREE.Vector3(0, 1, 0) : new THREE.Vector3(0, 0, -1)
      planes.push(new THREE.Plane(n, n.dot(c) * -1))
    }
    if (isLayers && layer) planes.push(new THREE.Plane(new THREE.Vector3(0, 0, -1), layer.z))
    for (const o of [t.mesh, t.ghost, t.patch]) if (o) { const mat = o.material as THREE.Material; mat.clippingPlanes = planes; mat.needsUpdate = true }
  }, [section, loading, mainKey, fieldKey, fieldName, deform, layer, isLayers])

  const unit = fieldName === 'energia_deformacion' ? 'mJ/mm³' : fieldName === 'von_mises' || fieldName === 'tension_residual' ? 'MPa' : /desplaz|^u$|elevacion/.test(fieldName) ? 'mm' : modeVector || /amplitud/.test(fieldName) ? 'relativo' : fieldName === 'acumulacion_calor' ? '(0 bien, 1 mal)' : ''
  const modeFreq = modeVector ? result?.metrics[`freq_${fieldName.split('_')[1]}_hz`] : undefined
  const PROCESS_LABELS: Record<string, string> = {
    desplazamiento_final: 'Deformación final (sin placa ni soportes)', desplazamiento_en_placa: 'Deformación en la placa',
    desplazamiento_tras_corte: 'Deformación tras cortar la placa', tension_residual: 'Tensión residual (final)',
    elevacion_rasqueta: 'Elevación frente a la rasqueta', acumulacion_calor: 'Acumulación de calor',
  }
  const fieldLabel = (n: string) => PROCESS_LABELS[n] ? PROCESS_LABELS[n] : n === 'von_mises' ? 'Von Mises' : n === 'energia_deformacion' ? 'Energía de deformación' : n === 'desplazamiento' ? 'Desplazamiento' : n === 'u' ? 'Desplazamiento (vector)'
    : /^modo_\d+$/.test(n) ? `Modo ${n.split('_')[1]}${result?.metrics[`freq_${n.split('_')[1]}_hz`] ? `, ${result!.metrics[`freq_${n.split('_')[1]}_hz`].toLocaleString('es-ES', { maximumFractionDigits: 1 })} Hz` : ''}`
    : /^modo_\d+_amplitud$/.test(n) ? `Modo ${n.split('_')[1]} (amplitud)` : n

  return (
    <div className="viewer" ref={host}>
      <div className="overlay">
        {inst && <span className="title">{inst.label || types[inst.type]?.label}</span>}
        {isOverhang && m?.overhang_pct !== undefined && <span className="sub warn">{pct(m.overhang_pct)} % de la superficie en voladizo (rojo; puede estar en el interior)</span>}
        {isThin && m?.thin_pct !== undefined && <span className="sub warn">{m.thin_volume_mm3 ? `${pct(m.thin_pct)} % del volumen más fino que el mínimo (rojo)` : 'Ninguna pared por debajo del mínimo'}</span>}
        {isSurface && m?.selected_area_mm2 !== undefined && <span className="sub">{m.selected_area_mm2 > 0 ? `${(m.selected_area_mm2 / 100).toLocaleString('es-ES', { maximumFractionDigits: 1 })} cm² elegidos${m.selected_faces ? `, ${m.selected_faces} cara${m.selected_faces === 1 ? '' : 's'} del STEP` : ''}` : 'Nada elegido aún'}</span>}
        {isField && m?.max_von_mises_mpa !== undefined && <span className="sub">Von Mises máx. {fmtNum(m.max_von_mises_mpa)} MPa{m.safety_factor ? `, coef. de seguridad ${fmtNum(m.safety_factor)}` : ''}</span>}
        {isField && modeFreq !== undefined && <span className="sub">{fmtNum(modeFreq)} Hz</span>}
        {isManifold && m?.longest_route_mm !== undefined && <span className="sub">{m.outlets} salidas, ruta más larga {m.longest_route_mm.toLocaleString("es-ES")} mm</span>}
        {!isOverhang && !isThin && !isSurface && m?.volume_mm3 !== undefined && <span className="sub">{fmtVolume(m.volume_mm3)}</span>}
        {!isSurface && !isField && !isPrep && m?.size_x_mm !== undefined && <span className="sub">{m.size_x_mm} × {m.size_y_mm} × {m.size_z_mm} mm</span>}
        {kind?.startsWith('proc.') && m && prepLine(kind, m) && <span className="sub">{prepLine(kind, m)}</span>}
        {plateInfo && isPrep && <span className="sub">{plateInfo.machine.name} mm, {plateInfo.machine.material}</span>}
        {loading && <span className="sub">cargando malla…</span>}
      </div>
      {isField && fields.length > 0 && (
        <div className="field-panel">
          <select className="select" value={fieldName} onChange={e => setFieldName(e.target.value)} aria-label="Campo">
            {fields.filter(f => !/_amplitud$/.test(f.name) && !(f.name === 'u' && fields.some(x => x.name === 'desplazamiento_final'))).map(f => <option key={f.name} value={f.name}>{fieldLabel(f.name)}</option>)}
          </select>
          <label className="check"><input type="checkbox" checked={deform} onChange={e => setDeform(e.target.checked)} />{modeVector ? 'Animar el modo' : 'Deformada (exagerada)'}</label>
        </div>
      )}
      {isField && range && fields.length > 0 && (
        <div className="legend" aria-label="Escala de colores">
          <span>{fmtNum(range.max)} {unit}</span>
          <div className="bar" />
          <span>{fmtNum(range.min)} {unit}</span>
        </div>
      )}
      {picking && ready && (
        <div className="pick-hint">
          <span>{hoverInfo ?? 'Pasa el ratón por la pieza: se resalta lo que se elegiría. Clic añade o quita.'}</span>
          {seedsText.trim() && <button className="btn small" onClick={() => run([{ op: 'set_params', node: node!, params: { seeds: '' } }])}>Quitar todo</button>}
        </div>
      )}
      {viewPorts.length > 1 && ready && (
        <div className="seg view-seg" role="group" aria-label="Qué ver">
          {viewPorts.map(o => (
            <button key={o.name} className={chosen?.name === o.name ? 'on' : ''} onClick={() => setPort(o.name)}>{o.label}</button>
          ))}
        </div>
      )}
      {isLayers && ready && layer && (
        <div className="layer-panel" aria-label="Capas">
          <div className="layer-head">
            <button className="btn small" onClick={() => setLayerIdx(i => Math.max(0, i - 1))} aria-label="Capa anterior">‹</button>
            <span>Capa {layer.index + 1} de {layer.count}, z = {layer.z.toLocaleString('es-ES', { minimumFractionDigits: 2, maximumFractionDigits: 3 })} mm</span>
            <button className="btn small" onClick={() => setLayerIdx(i => Math.min(layer.count - 1, i + 1))} aria-label="Capa siguiente">›</button>
          </div>
          <input type="range" min={0} max={layer.count - 1} value={layerIdx} onChange={e => setLayerIdx(Number(e.target.value))} aria-label="Capa" />
          <div className="layer-key">
            <span><i style={{ background: '#f2a33a' }} />Contorno</span>
            <span><i style={{ background: '#5aa9e6' }} />Rayado</span>
            <span><i style={{ background: '#b8894a' }} />Soportes</span>
          </div>
        </div>
      )}
      {!isOverhang && !isThin && !isSurface && !isManifold && !isField && !isBuild && node && ready && (
        <button className={`view-toggle ${overhangOn ? 'on' : ''}`} onClick={() => setOverhangOn(o => !o)} aria-pressed={overhangOn}
          title="Colorea en rojo las caras que miran hacia abajo con menos de 45° respecto a la placa">
          Voladizos a 45°
        </button>
      )}
      {node && ready && (
        <div className="seg section-seg" role="group" aria-label="Sección">
          <span>Sección</span>
          {(['no', 'x', 'y', 'z'] as const).map(k => (
            <button key={k} className={section === k ? 'on' : ''} onClick={() => setSection(k)} title={k === 'no' ? 'Pieza entera' : `Corta por el centro con un plano perpendicular a ${k.toUpperCase()}`}>
              {k === 'no' ? 'No' : k.toUpperCase()}
            </button>
          ))}
        </div>
      )}
      {!(isLayers && layer) && <div className="buildz">↑ Z, dirección de construcción</div>}
      {!node && <div className="empty">Sin geometría que mostrar.<br />Haz doble clic en un nodo para verlo aquí.</div>}
      {node && result && !ready && <div className="empty">{result.error ?? 'El nodo aún no tiene resultado'}</div>}
    </div>
  )
}

/** Turbo colour map (Google, polynomial fit): blue for low values, red for high. */
function turbo(x: number): [number, number, number] {
  const t = Math.min(1, Math.max(0, x))
  const r = 0.13572138 + t * (4.6153926 + t * (-42.66032258 + t * (132.13108234 + t * (-152.94239396 + t * 59.28637943))))
  const g = 0.09140261 + t * (2.19418839 + t * (4.84296658 + t * (-14.18503333 + t * (4.27729857 + t * 2.82956604))))
  const b = 0.1066733 + t * (12.64194608 + t * (-60.58204836 + t * (110.36276771 + t * (-89.90310912 + t * 27.34824973))))
  return [Math.min(1, Math.max(0, r)), Math.min(1, Math.max(0, g)), Math.min(1, Math.max(0, b))]
}

function fmtNum(v: number): string {
  const a = Math.abs(v)
  return v.toLocaleString('es-ES', { maximumFractionDigits: a >= 100 ? 0 : a >= 1 ? 2 : 4, useGrouping: false })
}

/** One line of what matters for each preparation and process node. */
function prepLine(kind: string, m: Record<string, number>): string | null {
  const n = (v: number, d = 2) => v.toLocaleString('es-ES', { maximumFractionDigits: d, useGrouping: false })
  switch (kind) {
    case 'proc.build': return m.parts !== undefined ? `${m.parts} pieza${m.parts === 1 ? '' : 's'}, ${n(m.build_height_mm, 1)} mm de alto, ${n(m.plate_use_pct, 1)} % de la placa` : null
    case 'proc.orient': return m.tilt_deg !== undefined ? `Girada ${n(m.tilt_deg, 1)}°: soporte estimado ${fmtVolume(m.support_estimate_mm3)} (antes ${fmtVolume(m.support_estimate_before_mm3)})` : null
    case 'proc.supports': return m.support_contact_mm2 !== undefined ? `Soportes: ${n(m.support_contact_mm2 / 100, 1)} cm² de contacto, ${fmtVolume(m.support_volume_mm3)} de material` : null
    case 'proc.slice': return m.layers !== undefined ? `${m.layers} capas, ${n(m.build_time_h, 1)} h estimadas; CLI comprobado (${n(m.cli_check_error_pct, 2)} % de diferencia)` : null
    case 'proc.simulate': return m.max_displacement_mm !== undefined ? `Deformación final ${n(m.max_displacement_mm, 3)} mm, tensión residual ${n(m.max_residual_stress_mpa, 0)} MPa${m.recoater_risk_layers ? `, ${m.recoater_risk_layers} capas con riesgo de rasqueta` : ''}` : null
    case 'proc.heat': return m.heat_risk_pct !== undefined ? `${n(m.heat_risk_pct, 1)} % del volumen con riesgo de acumular calor` : null
    case 'proc.calibrate': return m.predicted_tip_rise_mm !== undefined ? `Subida prevista de la punta ${n(m.predicted_tip_rise_mm, 3)} mm${m.calibrated_strain_permil ? `, deformación calibrada ${n(m.calibrated_strain_permil, 3)} ‰` : ''}` : null
    case 'proc.predeform': return m.deviation_before_mm !== undefined ? `Desviación ${n(m.deviation_before_mm, 3)} mm${m.deviation_after_mm !== undefined ? ` → ${n(m.deviation_after_mm, 3)} mm tras compensar` : ''}` : null
    case 'proc.machine': return m.plate_x_mm !== undefined ? `Deformación inherente ${n(m.inherent_strain_permil, 3)} ‰` : null
    default: return null
  }
}
