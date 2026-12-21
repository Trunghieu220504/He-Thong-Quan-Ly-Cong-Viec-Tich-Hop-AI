import { randomUUID } from 'node:crypto'
import { test, expect } from '@playwright/test'

test('Web + Projects + TaskManagement: a different project user cannot read the project or task', async ({ page, request }) => {
  const endpoint = process.env.E2E_API_URL
  if (!endpoint || process.env.VITE_USE_MOCK !== 'false') {
    throw new Error('Project isolation acceptance requires a real E2E_API_URL and VITE_USE_MOCK=false')
  }
  const api = endpoint.replace(/\/$/, '')
  async function register(label) {
    const email = `${label}-${randomUUID()}@example.test`
    const password = `${randomUUID()}Aa1!`
    const created = await request.post(`${api}/api/auth/register`, {
      data: { email, password, displayName: 'Synthetic Isolation User' },
    })
    expect(created.status()).toBe(201)
    const login = await request.post(`${api}/api/auth/login`, { data: { email, password } })
    expect(login.status()).toBe(200)
    const auth = await login.json()
    return { email, password, headers: { Authorization: `Bearer ${auth.accessToken}` } }
  }
  const owner = await register('owner')
  const outsider = await register('outsider')
  const secret = `Private-project-${randomUUID()}`
  const created = await request.post(`${api}/api/projects/`, {
    headers: owner.headers,
    data: { name: secret, description: 'Private synthetic project data' },
  })
  expect(created.status()).toBe(201)
  const project = await created.json()
  const taskName = `Private-task-${randomUUID()}`
  const createdTask = await request.post(`${api}/api/projects/${project.id}/tasks`, {
    headers: owner.headers, data: { title: taskName, priority: 'Low' },
  })
  expect(createdTask.status()).toBe(201)
  const task = await createdTask.json()
  for (const route of [`/api/projects/${project.id}`, `/api/projects/${project.id}/tasks`, `/api/tasks/${task.id}`]) {
    const foreign = await request.get(`${api}${route}`, { headers: outsider.headers })
    expect(foreign.status()).toBe(403)
    const body = await foreign.text()
    expect(body).not.toContain(secret)
    expect(body).not.toContain(taskName)
    const anonymous = await request.get(`${api}${route}`)
    expect(anonymous.status()).toBe(401)
  }
  await page.goto('/login')
  await page.locator('#email').fill(outsider.email)
  await page.locator('#password').fill(outsider.password)
  await page.locator('form button[type=submit]').click()
  await expect(page).toHaveURL(/\/projects$/)
  const denied = page.waitForResponse(response =>
    response.url() === `${api}/api/projects/${project.id}` && response.request().method() === 'GET')
  await page.goto(`/projects/${project.id}`)
  expect((await denied).status()).toBe(403)
  await expect(page.getByText(secret, { exact: true })).toHaveCount(0)
  await expect(page.getByText(taskName, { exact: true })).toHaveCount(0)
})
