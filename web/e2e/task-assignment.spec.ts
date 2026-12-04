import { expect, test, type APIRequestContext, type Page } from '@playwright/test'

type Account = { id: string; email: string; password: string; displayName: string }
type Tokens = { accessToken: string }

const apiBaseUrl = process.env.E2E_API_BASE_URL || 'http://127.0.0.1:5000'
const webBaseUrl = process.env.E2E_BASE_URL || 'http://localhost:3000'

function uniqueSuffix() {
  return `${Date.now()}-${Math.random().toString(36).slice(2, 10)}`
}

async function expectStatus(response: Awaited<ReturnType<APIRequestContext['post']>>, expected: number, action: string) {
  if (response.status() !== expected) {
    throw new Error(`${action} returned ${response.status()}: ${await response.text()}`)
  }
}

async function createAccount(request: APIRequestContext, role: string): Promise<Account> {
  const suffix = uniqueSuffix()
  const account = {
    email: `e2e-${role}-${suffix}@example.test`,
    password: `E2e!${suffix}StrongPassword`,
    displayName: `E2E ${role} ${suffix}`,
  }
  const response = await request.post(`${apiBaseUrl}/api/auth/register`, { data: account })
  await expectStatus(response, 201, `register ${role}`)
  const body = await response.json() as { id: string }
  return { ...account, id: body.id }
}

async function loginApi(request: APIRequestContext, account: Account): Promise<Tokens> {
  const response = await request.post(`${apiBaseUrl}/api/auth/login`, {
    data: { email: account.email, password: account.password },
  })
  await expectStatus(response, 200, `login ${account.email}`)
  return response.json() as Promise<Tokens>
}

async function createProjectFor(request: APIRequestContext, owner: Account, member: Account): Promise<string> {
  const ownerTokens = await loginApi(request, owner)
  const headers = { Authorization: `Bearer ${ownerTokens.accessToken}` }
  const projectResponse = await request.post(`${apiBaseUrl}/api/projects`, {
    headers,
    data: { name: `E2E project ${uniqueSuffix()}`, description: 'Playwright task assignment flow' },
  })
  await expectStatus(projectResponse, 201, 'create project')
  const project = await projectResponse.json() as { id: string }
  const memberResponse = await request.post(`${apiBaseUrl}/api/projects/${project.id}/members`, {
    headers,
    data: { userId: member.id, role: 'Member' },
  })
  await expectStatus(memberResponse, 201, 'add project member')
  return project.id
}

async function loginInBrowser(page: Page, account: Account) {
  await page.goto('/login')
  await page.locator('#email').fill(account.email)
  await page.locator('#password').fill(account.password)
  await page.locator('form button[type="submit"]').click()
  await expect(page).toHaveURL(/\/projects$/)
}

test('owner creates and assigns a task, then the assignee sees the notification', async ({ browser, page, request }) => {
  const owner = await createAccount(request, 'owner')
  const assignee = await createAccount(request, 'assignee')
  const projectId = await createProjectFor(request, owner, assignee)
  const taskTitle = `E2E assigned task ${uniqueSuffix()}`

  await loginInBrowser(page, owner)
  await page.goto(`/projects/${projectId}`)
  await expect(page.getByRole('heading', { name: /E2E project/i })).toBeVisible()
  await page.locator('.action-create-btn').click()

  const modal = page.locator('.modal-content').filter({ has: page.locator('#task-title') })
  await expect(modal).toBeVisible()
  await modal.locator('#task-title').fill(taskTitle)
  await modal.locator('button[type="submit"]').click()
  await expect(modal).toBeHidden()

  const taskCard = page.locator('.task-issue-card', { hasText: taskTitle })
  await expect(taskCard).toBeVisible()
  await taskCard.locator('.edit-btn').click()

  const detailModal = page.locator('.task-detail-modal')
  await expect(detailModal).toBeVisible()
  await detailModal.locator('#task-detail-assignee').selectOption(assignee.id)
  await detailModal.locator('.pmai-btn-primary').click()
  await expect(detailModal).toBeHidden()

  const assigneeContext = await browser.newContext({ baseURL: webBaseUrl })
  const assigneePage = await assigneeContext.newPage()
  try {
    await loginInBrowser(assigneePage, assignee)
    await assigneePage.goto(`/projects/${projectId}`)
    const bell = assigneePage.locator('.notification-bell-btn')
    await expect(bell).toBeVisible()
    await bell.click()
    const notification = assigneePage.locator('.notification-list-item', { hasText: taskTitle })
    await expect(notification).toBeVisible({ timeout: 45_000 })
    await expect(notification).toHaveClass(/unread/)
    await expect(assigneePage.locator('.notification-badge-count')).toHaveText(/^[1-9]/)
  } finally {
    await assigneeContext.close()
  }
})
