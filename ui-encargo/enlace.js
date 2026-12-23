// Botón en el lienzo de EVEREST-5 que lleva a la pantalla de encargos (la interfaz principal está compilada y no se puede editar).
const a = document.createElement("a");
a.href = "/encargo/";
a.textContent = "Nuevo encargo: texto → pieza";
a.style.cssText = "position:fixed;left:50%;bottom:14px;transform:translateX(-50%);z-index:50;background:#f2a33a;color:#1d1406;font:600 13px Barlow,'Segoe UI',sans-serif;padding:7px 14px;border-radius:4px;text-decoration:none";
document.body.append(a);
