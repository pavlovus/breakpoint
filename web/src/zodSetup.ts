import { config } from 'zod'

// zod compiles schemas with `new Function` when it can. The CSP forbids that (ADR-045) and the browser would log a
// violation for the attempt. Imported first in main.tsx: schemas read this setting when they are created.
config({ jitless: true })
