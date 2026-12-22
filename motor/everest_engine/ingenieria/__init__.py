"""Modelos de ingeniería de EVEREST: de un encargo (texto o croquis convertido en datos) a una pieza fabricable.

Orden de trabajo, siempre el mismo:
  1. encargo      qué se pide; lo que falta se supone y queda marcado
  2. fabricacion  proceso, máquina, material y orientación: deciden la forma desde el principio
  3. reglas       dimensionan, dan forma, limitan y comprueban; cada una con fuente y rango de validez
  4. trazado/red  recorrido y diámetros con un modelo 1D rápido
  5. geometria    lo simple en B-rep exacto, los nudos en implícito, todo unido en un sólido
  6. comprobar    FEA, CFD e impresión sobre esa misma geometría
  7. bucle        corrige las reglas con lo simulado y repite
La IA solo traduce lo que se pide a datos: ninguna medida sale de un modelo de lenguaje.
"""
