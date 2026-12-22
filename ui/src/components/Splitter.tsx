import { useRef } from 'react'

/** Drag handle that reports the pointer position as a fraction of its container. */
export default function Splitter({ dir, onChange }: { dir: 'col' | 'row'; onChange: (fraction: number) => void }) {
  const ref = useRef<HTMLDivElement>(null)
  const down = (e: React.PointerEvent) => {
    const parent = ref.current!.parentElement!
    const rect = parent.getBoundingClientRect()
    const move = (ev: PointerEvent) => {
      const f = dir === 'col' ? (ev.clientX - rect.left) / rect.width : (ev.clientY - rect.top) / rect.height
      onChange(Math.min(0.85, Math.max(0.15, f)))
    }
    const up = () => { window.removeEventListener('pointermove', move); window.removeEventListener('pointerup', up); document.body.classList.remove('dragging') }
    window.addEventListener('pointermove', move); window.addEventListener('pointerup', up)
    document.body.classList.add('dragging')
    e.preventDefault()
  }
  return <div ref={ref} className={`splitter ${dir}`} onPointerDown={down} role="separator" aria-orientation={dir === 'col' ? 'vertical' : 'horizontal'} />
}
