/**
 * The product's idea as a drawing: as virtual users grow, throughput levels off and p95 latency bends sharply
 * upward; where it crosses the limit is the breakpoint. Illustrative curves (no data), drawn once on mount.
 */
const W = 600
const H = 420
const X0 = 48
const X1 = 568
const Y_AXIS = 372
const LIMIT = 0.55

const latency = (u: number) => 0.15 + 0.08 * u + 0.004 * Math.exp(6 * u)
const throughput = (u: number) => 0.92 * Math.tanh(u / 0.52)
const x = (u: number) => X0 + u * (X1 - X0)
const yLatency = (l: number) => Y_AXIS - (l / 1.9) * 320
const yThroughput = (r: number) => Y_AXIS - r * 250

function path(f: (u: number) => number) {
  const points: string[] = []
  for (let i = 0; i <= 80; i++) {
    const u = i / 80
    points.push(`${x(u).toFixed(1)},${f(u).toFixed(1)}`)
  }
  return `M${points.join('L')}`
}

// Bisection for the crossing: the dot must sit exactly on the line, not near it.
function crossing() {
  let lo = 0
  let hi = 1
  for (let i = 0; i < 30; i++) {
    const mid = (lo + hi) / 2
    if (latency(mid) < LIMIT) lo = mid
    else hi = mid
  }
  return lo
}

const BREAK = crossing()
const LATENCY_PATH = path((u) => yLatency(latency(u)))
const THROUGHPUT_PATH = path((u) => yThroughput(throughput(u)))

export function KneeCurve({ className = '' }: { className?: string }) {
  const bx = x(BREAK)
  const by = yLatency(LIMIT)
  return (
    <svg viewBox={`0 0 ${W} ${H}`} className={className} aria-hidden focusable={false}>
      <defs>
        <pattern id="knee-grid" width="26" height="26" patternUnits="userSpaceOnUse">
          <path d="M26 0H0V26" fill="none" stroke="currentColor" strokeOpacity="0.07" />
        </pattern>
      </defs>
      <rect width={W} height={H} fill="url(#knee-grid)" />
      <path d={`M${X0} ${Y_AXIS}H${X1}`} stroke="currentColor" strokeOpacity="0.35" />
      <text x={X1} y={Y_AXIS + 26} textAnchor="end" fill="currentColor" fillOpacity="0.5" fontSize="13">virtual users</text>

      {/* The limit the latency must stay under (dashed, like the charts' threshold line). */}
      <g className="animate-fade [animation-delay:600ms]">
        <path d={`M${X0} ${by}H${X1}`} stroke="var(--signal)" strokeOpacity="0.7" strokeDasharray="5 6" />
        <text x={X0 + 4} y={by - 10} fill="var(--signal)" fontSize="13">p95 limit</text>
      </g>

      <path d={THROUGHPUT_PATH} fill="none" stroke="currentColor" strokeOpacity="0.4" strokeWidth="2" strokeDasharray="2 5" strokeLinecap="round" className="animate-fade [animation-delay:300ms]" />
      <text x={x(0.84)} y={yThroughput(throughput(0.84)) - 14} textAnchor="end" fill="currentColor" fillOpacity="0.5" fontSize="13" className="animate-fade [animation-delay:900ms]">
        requests/s levels off
      </text>

      <path d={LATENCY_PATH} pathLength={1} fill="none" stroke="currentColor" strokeWidth="3" strokeLinecap="round" strokeLinejoin="round" strokeDasharray="1" className="animate-draw" />
      <text x={x(0.99) - 10} y={yLatency(latency(0.99))} textAnchor="end" fill="currentColor" fontSize="13" className="animate-fade [animation-delay:1500ms]">
        p95 latency
      </text>

      <g className="animate-fade [animation-delay:1300ms]">
        <path d={`M${bx} ${by + 10}V${Y_AXIS}`} stroke="var(--signal)" strokeOpacity="0.45" strokeDasharray="2 4" />
      </g>
      <g style={{ transformOrigin: `${bx}px ${by}px` }} className="animate-pop [animation-delay:1350ms]">
        <circle cx={bx} cy={by} r="16" fill="var(--signal)" fillOpacity="0.16" />
        <circle cx={bx} cy={by} r="6.5" fill="var(--signal)" />
      </g>
    </svg>
  )
}
