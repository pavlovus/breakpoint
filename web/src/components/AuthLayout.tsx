import type { ReactNode } from 'react'
import { BrandMark } from './icons'
import { KneeCurve } from './KneeCurve'

/** The page around signing in and registering. */
export function AuthLayout({ children }: { children: ReactNode }) {
  return (
    <main className="grid min-h-screen bg-paper text-ink lg:grid-cols-[minmax(0,1fr)_minmax(0,1.2fr)]">
      <div className="flex flex-col px-6 py-8 sm:px-12">
        <div className="flex items-center gap-2 text-[15px] font-semibold tracking-tight font-stretch-semi-expanded">
          <BrandMark className="h-6 w-6" />
          Breakpoint
        </div>

        <div className="my-auto w-full max-w-sm animate-rise py-12">{children}</div>

        <p className="max-w-sm text-xs leading-relaxed text-muted">
          Test only systems you own or are authorized to test. Every target proves its ownership first, and load stays within fixed caps.
        </p>
      </div>

      {/* The idea of the product in one picture; decorative, so it is hidden on small screens and from screen readers. */}
      <div className="relative m-3 hidden overflow-hidden rounded-2xl bg-[#131b2c] text-[#e8ecf3] ring-1 ring-white/5 lg:flex lg:flex-col">
        <KneeCurve className="mt-auto w-full px-6 pt-10" />
        <div className="px-12 pt-4 pb-12">
          <p className="max-w-[18ch] text-[2.6rem] leading-[1.05] font-semibold tracking-tight font-stretch-expanded">
            Find where your app breaks before your users do.
          </p>
          <p className="mt-4 max-w-md text-[15px] leading-relaxed text-[#e8ecf3]/65">
            Ramp up virtual users against your own app, watch latency live, and get a report that names the load it handled.
          </p>
        </div>
      </div>
    </main>
  )
}
