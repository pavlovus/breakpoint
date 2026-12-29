import type { ChildProcess } from 'node:child_process'
import { expect, test, type Page } from '@playwright/test'
import { expectAccessible } from './accessibility.ts'
import { setting, startApp, stopApp, waitUntilReady } from './processes.ts'

let agent: ChildProcess | undefined
let slowshop: ChildProcess | undefined

test.afterAll(async () => {
  await Promise.all([stopApp(agent), stopApp(slowshop)])
})

async function signIn(page: Page, email: string) {
  await page.goto('/')
  await expect(page.getByRole('button', { name: 'Sign in' })).toBeVisible()
  await page.getByLabel('Email').fill(email)
  await page.getByLabel('Password').fill(setting('E2E_PASSWORD'))
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('heading', { name: 'Projects', level: 1 })).toBeVisible()
}

/** The whole product once (§18): register an agent, verify a target, run a scenario, watch it, share it, read the report. */
test('from an empty project to a shared report', async ({ browser, page: admin, baseURL }) => {
  const slowshopOrigin = `http://localhost:${setting('E2E_SLOWSHOP_PORT')}`

  await test.step('an admin registers an agent, which comes online', async () => {
    await admin.goto('/')
    await expect(admin.getByRole('button', { name: 'Sign in' })).toBeVisible()
    await expectAccessible(admin, 'login')
    await signIn(admin, 'admin@breakpoint.local')

    await admin.goto('/admin/agents')
    await admin.getByLabel('New agent').fill('e2e-agent')
    await admin.getByRole('button', { name: 'Register' }).click()
    const file = await admin.getByLabel('Agent settings file', { exact: true }).innerText()
    const settings = Object.fromEntries([...file.matchAll(/^(Agent__\w+)=(.*)$/gm)].map(([, key, value]) => [key!, value!]))
    expect(Object.keys(settings)).toEqual(expect.arrayContaining(['Agent__Id', 'Agent__Secret']))
    agent = startApp('Breakpoint.Agent', {
      ...settings,
      DOTNET_ENVIRONMENT: 'Development',
      Agent__ControlPlaneUrl: `${baseURL}/`,
      Agent__AllowLoopbackTargets: 'true',
      Agent__HeartbeatIntervalSeconds: '1',
    })
    await expect(admin.getByRole('row', { name: /e2e-agent/ }).getByText('Online')).toBeVisible({ timeout: 40_000 })
    await expectAccessible(admin, 'agents')
    await admin.goto('/admin/users')
    await expect(admin.getByText('user@breakpoint.local')).toBeVisible()
    await expectAccessible(admin, 'users')
    await admin.goto('/admin/audit')
    await expect(admin.getByRole('table')).toBeVisible()
    await expectAccessible(admin, 'audit log')
  })

  await test.step('the admin makes a password reset link, and its holder chooses a password', async () => {
    await admin.goto('/admin/users')
    await admin.getByRole('button', { name: 'Reset password of user@breakpoint.local' }).click()
    const url = await admin.getByLabel('Password reset link', { exact: true }).innerText()
    await expectAccessible(admin, 'users with a reset link')
    const holder = await (await browser.newContext()).newPage()
    await holder.goto(url)
    await expect(holder.getByRole('heading', { name: 'Choose a new password' })).toBeVisible()
    await expectAccessible(holder, 'new password')
    // The same one again, so the steps below can sign in either way.
    await holder.getByLabel('New password').fill(setting('E2E_PASSWORD'))
    await holder.getByRole('button', { name: 'Save the password' }).click()
    await expect(holder.getByRole('heading', { name: 'Password changed' })).toBeVisible()
    await holder.context().close()
  })

  let scenarioUrl = ''
  const user = await (await browser.newContext()).newPage()
  user.on('dialog', (dialog) => dialog.accept())

  await test.step('a user adds a target and verifies it with the published token', async () => {
    await signIn(user, 'user@breakpoint.local')
    await user.getByLabel('New project').fill('E2E shop')
    await user.getByRole('button', { name: 'Create' }).click()
    await expectAccessible(user, 'projects')
    await user.getByRole('link', { name: /E2E shop/ }).click()
    await user.getByLabel('Add a target').fill(slowshopOrigin)
    await user.getByRole('button', { name: 'Add' }).click()

    const token = await user.getByText(/^bpv_/).innerText()
    slowshop = startApp('Slowshop.Api', {
      ASPNETCORE_ENVIRONMENT: 'Development',
      ASPNETCORE_URLS: slowshopOrigin,
      ConnectionStrings__Default: setting('E2E_SLOWSHOP_DB'),
      Verification__Token: token,
    })
    await waitUntilReady(`${slowshopOrigin}/health/ready`)
    await user.getByRole('button', { name: 'Verify now' }).click()
    await expect(user.getByText('Verified. You can now run scenarios against this target.')).toBeVisible()
    await expectAccessible(user, 'target')
    await user.getByRole('link', { name: 'Project' }).click()
    await expect(user.getByRole('link', { name: new RegExp(slowshopOrigin) })).toContainText('Verified')
    await expectAccessible(user, 'project')
  })

  await test.step('the user describes a scenario and starts it', async () => {
    await user.getByRole('button', { name: 'Scenarios' }).click()
    await user.getByRole('button', { name: 'New scenario' }).click()
    await user.getByLabel('Scenario name').fill('E2E browse')
    await user.getByLabel('Path').first().fill('/api/products?page=1')
    await user.getByLabel('Stage 1 duration').fill('4')
    await user.getByLabel('Stage 1 virtual users').fill('3')
    await user.getByLabel('Stage 2 duration').fill('8')
    await user.getByLabel('Stage 2 virtual users').fill('3')
    // Generous: this checks the product, not how fast the build machine is.
    await user.getByLabel('p95 latency (ms)').last().fill('9000')
    await user.getByRole('button', { name: 'Save', exact: true }).click()
    await expect(user.getByText('Saved as version 2.')).toBeVisible()
    await expectAccessible(user, 'scenario')
    scenarioUrl = user.url()
    await user.getByRole('button', { name: 'Start run' }).click()
    await expect(user).toHaveURL(/\/runs\//)
  })

  const viewer = await (await browser.newContext()).newPage()

  await test.step('a viewer without an account follows the run live', async () => {
    await user.getByRole('button', { name: 'Create share link' }).click()
    const url = await user.getByText(/\/r\/bps_/).innerText()
    await expect(user.getByRole('region', { name: 'Live charts' })).toBeVisible({ timeout: 30_000 })
    await viewer.goto(url)
    await expect(viewer.getByRole('region', { name: 'Live charts' })).toBeVisible()
  })

  await test.step('the run ends in a report for both', async () => {
    const verdict = 'Passed: the thresholds held'
    await expect(user.getByRole('heading', { name: verdict })).toBeVisible({ timeout: 60_000 })
    await expect(viewer.getByRole('heading', { name: verdict })).toBeVisible({ timeout: 20_000 })
    await expect(user.getByRole('region', { name: 'Charts' })).toBeVisible()
    await expect(user.getByText(/\/r\/bps_/)).toBeVisible()
    await expectAccessible(user, 'report')
    await expectAccessible(viewer, 'shared report')
  })

  await test.step('a revoked link stops working', async () => {
    await user.getByRole('button', { name: 'Revoke link' }).click()
    await expect(user.getByText('Not shared.')).toBeVisible()
    await viewer.reload()
    await expect(viewer.getByText(/This link doesn.t work/)).toBeVisible()
  })

  await test.step('a second run is compared with the baseline', async () => {
    await user.getByRole('button', { name: 'Mark as baseline' }).click()
    await expect(user.getByText('Baseline of this scenario')).toBeVisible()
    await user.goto(scenarioUrl)
    await user.getByRole('button', { name: 'Start run' }).click()
    await expect(user.getByRole('heading', { name: /^Passed/ })).toBeVisible({ timeout: 60_000 })
    await user.getByRole('link', { name: /Compare with the baseline/ }).click()
    await expect(user).toHaveURL(/\/compare\//)
    await expect(user.getByRole('table').first()).toBeVisible()
    await expectAccessible(user, 'comparison')
  })
})
