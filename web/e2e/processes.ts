import { spawn, type ChildProcess } from 'node:child_process'
import { createWriteStream } from 'node:fs'
import { join, resolve } from 'node:path'

const configuration = process.env.E2E_CONFIGURATION ?? 'Debug'
const repository = resolve(import.meta.dirname, '../..')

export function setting(name: string): string {
  const value = process.env[name]
  if (value === undefined) throw new Error(`${name} is not set: run scripts/e2e.sh.`)
  return value
}

/** Starts one of the .NET apps from its build output; its log goes to the test results. */
export function startApp(project: string, env: Record<string, string>): ChildProcess {
  const directory = join(repository, 'src', project)
  const app = spawn('dotnet', [join(directory, `bin/${configuration}/net10.0/${project}.dll`)], {
    cwd: directory,
    env: { ...process.env, ...env, APPLICATIONINSIGHTS_CONNECTION_STRING: '' },
    stdio: ['ignore', 'pipe', 'pipe'],
  })
  const log = createWriteStream(join(setting('E2E_LOGS'), `${project}.log`))
  app.stdout.pipe(log)
  app.stderr.pipe(log)
  return app
}

export async function stopApp(app: ChildProcess | undefined): Promise<void> {
  if (app === undefined || app.exitCode !== null || app.signalCode !== null) return
  const exited = new Promise((done) => app.once('exit', done))
  app.kill('SIGTERM')
  await exited
}

export async function waitUntilReady(url: string): Promise<void> {
  for (let attempt = 0; attempt < 60; attempt++) {
    const ok = await fetch(url).then((r) => r.ok, () => false)
    if (ok) return
    await new Promise((next) => setTimeout(next, 500))
  }
  throw new Error(`${url} did not become ready.`)
}
