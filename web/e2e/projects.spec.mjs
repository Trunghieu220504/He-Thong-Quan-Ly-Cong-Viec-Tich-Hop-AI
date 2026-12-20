import { randomUUID } from 'node:crypto'
import { test, expect } from '@playwright/test'

test.beforeEach(() => {
  if (!process.env.E2E_API_URL) throw new Error('E2E_API_URL must point to the real PMS-235 API')
  if (process.env.VITE_USE_MOCK !== 'false') throw new Error('Browser acceptance requires VITE_USE_MOCK=false')
})

test('Web + Identity + Projects: login and create project persist through the real API', async ({ page, request }) => {
  const api = process.env.E2E_API_URL.replace(/\/$/, '')
  const id = randomUUID()
  const email = `browser-${id}@example.test`
  const password = `${randomUUID()}Aa1!`
  const registration = await request.post(`${api}/api/auth/register`, {
    data: { email, password, displayName: 'Synthetic Browser User' },
  })
  expect(registration.status()).toBe(201)
  await page.goto('/login')
  await page.locator('#email').fill(email)
  await page.locator('#password').fill(password)
  const loggedIn = page.waitForResponse(response => response.url() === `${api}/api/auth/login` && response.request().method() === 'POST')
  await page.locator('form button[type=submit]').click()
  const login = await loggedIn
  expect(login.status()).toBe(200)
  const tokens = await login.json()
  await expect(page).toHaveURL(/\/projects$/)
  await page.locator('.space-headline-row button').click()
  const name = `Ki\u1ec3m th\u1eed d\u1ef1 \u00e1n ${id}`
  await page.locator('#proj-name').fill(name)
  await page.locator('#proj-desc').fill('Synthetic PMS-236 integration data')
  const createdResponse = page.waitForResponse(response =>
    response.url().replace(/\/$/, '') === `${api}/api/projects` && response.request().method() === 'POST')
  await page.locator('.modal-content button[type=submit]').click()
  const created = await createdResponse
  expect(created.status()).toBe(201)
  const project = await created.json()
  await expect(page.getByRole('heading', { name, exact: true })).toBeVisible()
  const persisted = await request.get(`${api}/api/projects/${project.id}`, {
    headers: { Authorization: `Bearer ${tokens.accessToken}` },
  })
  expect(persisted.status()).toBe(200)
  expect((await persisted.json()).name).toBe(name)
  await page.reload()
  await expect(page.getByRole('heading', { name, exact: true })).toBeVisible()
})

test('Web: anonymous navigation redirects to login', async ({ page }) => {
  await page.goto('/projects')
  await expect(page).toHaveURL(/\/login$/)
  await expect(page.locator('#email')).toBeVisible()
})
