import * as THREE from "three";
import { OrbitControls } from "./three/OrbitControls.js";

const $ = (id) => document.getElementById(id);
const num = (v, d = 2) => (v == null ? "–" : Number(v).toLocaleString("es", { maximumFractionDigits: d }));
const esc = (s) => String(s).replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" })[c]);

let datos = {};            // correcciones hechas en la pantalla: mandan sobre el texto
let actual = null;         // último encargo leído
let cap = null, trabajo = null, lecturas = 0;

async function api(ruta, cuerpo) {
  const r = await fetch("/api/encargo/" + ruta, cuerpo === undefined ? {} : { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(cuerpo) });
  const j = await r.json();
  if (!r.ok) throw new Error(j.error || r.statusText);
  return j;
}

function error(t) {
  $("error").textContent = t || "";
  $("error").hidden = !t;
}

/* ---------------------------------------------------------------- leer y confirmar */

const cambia = (clave, valor) => { datos[clave] = valor; lee(); };
const CAMPOS = [
  { n: "Proceso", s: "proceso", op: () => ({ lpbf: "Impreso en metal (LPBF)", cnc: "Mecanizado de bloque" }), v: (e) => e.proceso, pon: (v) => { datos.proceso = v; delete datos.material; datos.material = v === "cnc" ? "al6082" : "alsi10mg"; lee(); } },
  { n: "Material", s: "material", op: () => cap.materiales, v: (e) => e.material },
  { n: "Fluido", s: "fluido", op: (e) => ({ "": e.fluido.nombre, ...cap.fluidos }), v: () => "", pon: (v) => v && (delete datos.temperatura_c, cambia("fluido", v)) },
  { n: "Caudal (L/min)", s: "caudal", k: "caudal_l_min" },
  { n: "Presión (bar)", s: "presión", k: "presion_bar" },
  { n: "Temperatura (°C)", s: "temperatura", k: "temperatura_c", pon: (v) => cambiaFluido(v) },
  { n: "Largo (mm)", s: "espacio", eje: 0 }, { n: "Fondo (mm)", s: "espacio", eje: 1 }, { n: "Alto (mm)", s: "espacio", eje: 2 },
  { n: "Reparto de caudal (± %)", s: "tolerancia de reparto", k: "reparto_tol_pct" },
  { n: "Seguridad", s: "coeficiente", k: "seguridad" },
];
const cambiaFluido = (v) => cambia("temperatura_c", v);

function pintaCampos(e) {
  const caja = $("campos");
  caja.replaceChildren();
  const sup = e.supuestos.join(" ").toLowerCase();
  for (const c of CAMPOS) {
    const l = document.createElement("label");
    l.className = "campo";
    l.innerHTML = `<span>${c.n}${sup.includes(c.s + " no indicad") ? "<small>supuesto</small>" : ""}</span>`;
    let i;
    if (c.op) {
      i = document.createElement("select");
      for (const [k, v] of Object.entries(c.op(e))) i.add(new Option(v, k));
      i.value = c.v(e);
      i.onchange = () => (c.pon || ((v) => cambia(c.s, v)))(i.value);
    } else {
      i = document.createElement("input");
      i.type = "number"; i.step = "any";
      i.value = c.k ? e[c.k] : e.espacio.max[c.eje] - e.espacio.min[c.eje];
      i.onchange = () => {
        const v = parseFloat(i.value);
        if (!isFinite(v)) return;
        if (c.k) return (c.pon || ((x) => cambia(c.k, x)))(v);
        const m = [0, 1, 2].map((k) => e.espacio.max[k] - e.espacio.min[k]);
        m[c.eje] = v;
        cambia("espacio", { min: [0, 0, 0], max: m });
      };
    }
    l.append(i);
    caja.append(l);
  }
}

function muestra(r, deClaude = false) {
  actual = r;
  error();
  $("entendido").hidden = $("papel").hidden = false;
  $("vacio").hidden = $("visor").hidden = $("resultado").hidden = $("marcha").hidden = true;
  $("papel").classList.remove("abajo");
  $("croquis").innerHTML = r.croquis;
  $("origen").hidden = !deClaude;
  $("origen").textContent = deClaude ? "Lo ha leído Claude. Compruébalo con tu croquis antes de generar." : "";
  pintaCampos(r.encargo);
  $("supuestos").innerHTML = r.supuestos.length ? `<h2>Lo que no decías y he supuesto</h2><ul>${r.supuestos.map((s) => `<li>${esc(s)}</li>`).join("")}</ul>` : "";
}

async function lee() {
  $("leer").disabled = true;
  try {
    const r = await api("leer", { texto: $("texto").value, datos });
    lecturas++;
    muestra(r);
  } catch (e) { error(e.message); }
  $("leer").disabled = false;
}

$("leer").onclick = () => { datos = {}; lee(); };
$("texto").onkeydown = (e) => { if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) $("leer").click(); };

/* ---------------------------------------------------------------- generar */

$("generar").onclick = async () => {
  try {
    const t = await api("generar", { encargo: actual.encargo, simular: $("simular").checked, vueltas: +$("vueltas").value || 4, nudos: $("nudos").value });
    sigue(t.id);
  } catch (e) { error(e.message); }
};
$("parar").onclick = () => trabajo && api(trabajo + "/parar", {});

async function sigue(id) {
  trabajo = id;
  $("generar").disabled = true;
  $("marcha").hidden = false;
  $("visor").hidden = $("resultado").hidden = true;
  $("marcha").scrollIntoView({ block: "nearest" });
  while (trabajo === id) {
    let t;
    try { t = await api(id); } catch (e) { error(e.message); break; }
    $("paso").textContent = t.estado === "en_cola" ? "En cola" : t.paso || "Preparando";
    $("tiempo").textContent = num(t.segundos, 0) + " s";
    $("barra").value = t.fraccion;
    if (t.estado === "listo") { await resultado(id, t.resultado); break; }
    if (t.estado === "error" || t.estado === "parado") { error(t.estado === "error" ? t.error : "Generación parada."); $("marcha").hidden = true; break; }
    await new Promise((s) => setTimeout(s, 800));
  }
  $("generar").disabled = false;
  lista();
}

async function resultado(id, d) {
  $("marcha").hidden = true;
  $("vacio").hidden = true;
  $("papel").classList.add("abajo");
  $("visor").hidden = $("resultado").hidden = false;
  const f = (n, x = "") => `/api/encargo/${id}/fichero/${encodeURIComponent(n)}${x}`;
  const fila = (v) => (v === true ? '<td class="si">cumple</td>' : v === false ? '<td class="no">no cumple</td>' : `<td class="nc">${esc(v || "sin comprobar")}</td>`);
  const simulado = d.fea || d.cfd;
  $("resultado").innerHTML = `
    <p class="veredicto ${d.cumple ? "si" : "no"}">${d.cumple ? (simulado ? "Cumple lo comprobado" : "Diseñada por reglas, sin simular") : "No cumple todo"}</p>
    ${d.avisos.length ? `<div class="avisos">${d.avisos.map((a) => `<p>${esc(a)}</p>`).join("")}</div>` : ""}
    <table>${d.estado.map(([q, v, c]) => `<tr><td>${esc(q)}</td><td>${esc(v)}</td>${fila(c)}</tr>`).join("")}</table>
    <div class="acciones"><a class="principal" href="${f(d.ficheros.step)}">Descargar STEP</a>
      ${d.ficheros.step_impresion ? `<a href="${f(d.ficheros.step_impresion)}">STEP para imprimir</a>` : ""}
      <a href="${f(d.ficheros.informe)}" target="_blank" rel="noopener">Informe completo</a><button id="lienzo">Llevar al lienzo</button></div>
    <p class="nota">${num(d.ficha.area_exacta_pct, 1)} % de la superficie es exacta (${d.ficha.caras_exactas} caras) y ${d.ficha.caras_nurbs} son NURBS, en un solo sólido. Masa ${num(d.masa_g, 0)} g.</p>
    ${d.historial.length > 1 ? `<h2>Vueltas</h2><div class="tabla"><table><tr><th>Vuelta</th><th>Diámetros (mm)</th><th>Espesores (mm)</th><th>Masa</th><th>Tensión</th><th>Desvío</th></tr>${d.historial
      .map((h) => `<tr><td>${h.vuelta}</td><td>${h.diametros_mm.map((x) => num(x, 1)).join(" · ")}</td><td>${h.espesores_mm.map((x) => num(x, 1)).join(" · ")}</td><td>${num(h.masa_g, 0)} g</td><td>${num(h.tension_mpa, 0)} MPa</td><td>${num(h.desviacion_reparto_pct, 1)} %</td></tr>`).join("")}</table></div>` : ""}
    <details><summary>Lo que queda sin comprobar</summary><ul>${d.sin_comprobar.map((x) => `<li>${esc(x)}</li>`).join("")}</ul></details>`;
  $("lienzo").onclick = async (ev) => {
    ev.target.disabled = true;
    try { const r = await api(id + "/lienzo", {}); ev.target.textContent = `En el lienzo como «${r.nodo}»`; } catch (e) { error(e.message); ev.target.disabled = false; }
  };
  const b = await (await fetch(f("visor.bin"))).arrayBuffer();
  pieza(b);
  $("visor").scrollIntoView({ block: "start" });
}

/* ---------------------------------------------------------------- visor */

const CLASES = [["Exterior exacto", 0xb9bec7], ["Roscas y taladros", 0xf2a33a], ["Canal exacto", 0x5b9bd5], ["Nudo NURBS", 0x6cb39f], ["Canal de nudo NURBS", 0x3f7fc4]];
let v3 = null;

function visor() {
  if (v3) return v3;
  const c = $("lienzo3d");
  const r = new THREE.WebGLRenderer({ canvas: c, antialias: true });
  r.setPixelRatio(Math.min(devicePixelRatio, 2));
  r.localClippingEnabled = true;
  const escena = new THREE.Scene();
  escena.background = new THREE.Color(0x1b1e22);
  const cam = new THREE.PerspectiveCamera(35, 1, 1, 5000);
  cam.up.set(0, 0, 1);
  escena.add(new THREE.HemisphereLight(0xffffff, 0x4a5059, 1.6));
  const sol = new THREE.DirectionalLight(0xffffff, 2.0);
  cam.add(sol);
  sol.position.set(0.4, 0.7, 1);
  escena.add(cam);
  const org = new OrbitControls(cam, c);
  const plano = new THREE.Plane(new THREE.Vector3(0, -1, 0), 1e6);
  const pinta = () => {
    const w = c.clientWidth, h = c.clientHeight;
    if (!w) return;
    r.setSize(w, h, false);
    cam.aspect = w / h;
    cam.updateProjectionMatrix();
    r.render(escena, cam);
  };
  org.addEventListener("change", pinta);
  new ResizeObserver(pinta).observe(c);
  return (v3 = { escena, cam, org, plano, pinta, grupo: null, caja: null });
}

function pieza(buf) {
  const v = visor();
  const n = new DataView(buf).getUint32(4, true);
  const T = new Float32Array(buf.slice(8, 8 + 36 * n)), N = new Float32Array(buf.slice(8 + 36 * n, 8 + 72 * n)), C = new Uint8Array(buf, 8 + 72 * n, n);
  if (v.grupo) { v.grupo.traverse((o) => o.geometry?.dispose()); v.escena.remove(v.grupo); }
  v.grupo = new THREE.Group();
  const usadas = [];
  CLASES.forEach(([nombre, color], k) => {
    const idx = [];
    for (let i = 0; i < n; i++) if (C[i] === k) idx.push(i);
    if (!idx.length) return;
    usadas.push([nombre, color]);
    const p = new Float32Array(9 * idx.length), q = new Float32Array(9 * idx.length);
    idx.forEach((i, j) => { p.set(T.subarray(9 * i, 9 * i + 9), 9 * j); q.set(N.subarray(9 * i, 9 * i + 9), 9 * j); });
    const g = new THREE.BufferGeometry();
    g.setAttribute("position", new THREE.BufferAttribute(p, 3));
    g.setAttribute("normal", new THREE.BufferAttribute(q, 3));
    v.grupo.add(new THREE.Mesh(g, new THREE.MeshStandardMaterial({ color, metalness: 0.15, roughness: 0.55, clippingPlanes: [v.plano], side: THREE.FrontSide })));
    // el interior del material, visto al cortar
    v.grupo.add(new THREE.Mesh(g, new THREE.MeshBasicMaterial({ color: 0x8a4b1e, clippingPlanes: [v.plano], side: THREE.BackSide })));
  });
  v.escena.add(v.grupo);
  v.caja = new THREE.Box3().setFromObject(v.grupo);
  const c = v.caja.getCenter(new THREE.Vector3()), R = v.caja.getSize(new THREE.Vector3()).length() / 2;
  v.org.target.copy(c);
  v.cam.position.copy(c).add(new THREE.Vector3(-0.55, -0.95, 0.65).normalize().multiplyScalar(R / Math.sin((17.5 * Math.PI) / 180) * 1.02));
  v.cam.near = R / 50; v.cam.far = R * 20;
  v.org.update();
  $("leyenda").innerHTML = usadas.map(([t, col]) => `<li><i style="background:#${col.toString(16).padStart(6, "0")}"></i>${t}</li>`).join("");
  $("corte").value = 1;
  corta();
}

function corta() {
  const v = v3;
  if (!v?.caja) return;
  const e = +$("eje").value, t = +$("corte").value, a = v.caja.min.getComponent(e), b = v.caja.max.getComponent(e);
  // se quita la parte más cercana a la cámara: el corte entra desde delante, desde la izquierda o desde arriba
  const s = e === 2 ? -1 : 1, nrm = new THREE.Vector3().setComponent(e, s);
  const pos = e === 2 ? a + t * (b - a) + (t >= 1 ? 1 : 0) : b - t * (b - a) - (t >= 1 ? 1 : 0);
  v.plano.set(nrm, -s * pos);
  v.pinta();
}
$("corte").oninput = $("eje").onchange = corta;

/* ---------------------------------------------------------------- arranque */

async function lista() {
  const l = await api("lista").catch(() => []);
  const s = $("lista");
  s.replaceChildren(new Option(l.length ? "Elige uno" : "Ninguno", ""));
  for (const x of l) if (x.estado === "listo" || x.estado === "calculando") s.add(new Option(`${x.nombre} · ${x.id.replace(/^(\d{4})(\d\d)(\d\d)-(\d\d)(\d\d).*/, "$3/$2 $4:$5")}`, x.id));
}
$("lista").onchange = async (e) => {
  if (!e.target.value) return;
  const id = e.target.value, t = await api(id);
  error();
  $("papel").hidden = true;
  t.estado === "listo" ? (trabajo = null, resultado(id, t.resultado)) : sigue(id);
};

(async () => {
  try {
    cap = await api("capacidades");
    $("capaz").textContent = [cap.openfoam ? "" : "OpenFOAM no está instalado: el caudal se queda en el modelo 1D, sin CFD.", cap.rhino ? "" : "Rhino no está instalado: los nudos los hace EVEREST."].filter(Boolean).join(" ");
    $("nudos").options[1].disabled = !cap.rhino;
  } catch (e) { error(e.message); }
  lista();
  const u = await api("ultimo").catch(() => ({ lecturas: 0 }));
  lecturas = u.lecturas;
  if (u.leido) muestra(u.leido);
  const id = new URLSearchParams(location.search).get("id");
  if (id) { const t = await api(id).catch((e) => error(e.message)); if (t) t.estado === "listo" ? resultado(id, t.resultado) : sigue(id); }
  // lo que lea Claude (Sherpa) mientras esta pantalla está abierta
  setInterval(async () => {
    const x = await api("ultimo").catch(() => null);
    if (x && x.lecturas > lecturas && !$("generar").disabled) { lecturas = x.lecturas; datos = x.leido.datos; $("texto").value = ""; muestra(x.leido, true); }
  }, 3000);
})();
