import { after, afterEach, before, test } from 'node:test'
import assert from 'node:assert/strict'
import { createServer } from 'vite'

let server
let apiClient
let ApiError
let store
const originalFetch = globalThis.fetch
const originalStorage = globalThis.localStorage
const tokens = {
  accessToken: 'test-access', refreshToken: 'test-refresh',
  accessTokenExpiresAtUtc: '2099-01-01T00:00:00Z',
  refreshTokenExpiresAtUtc: '2099-01-02T00:00:00Z',
}

before(async () => {
  const values = new Map()
  globalThis.localStorage = {
    getItem: key => values.get(key) ?? null,
    setItem: (key, value) => values.set(key, value),
    removeItem: key => values.delete(key),
  }
  server = await createServer({ server: { middlewareMode: true }, appType: 'custom' })
  const api = await server.ssrLoadModule('/src/api/client.ts')
  apiClient = api.apiClient
  ApiError = api.ApiError
  store = (await server.ssrLoadModule('/src/stores/authStore.ts')).useAuthStore
})

afterEach(() => {
  globalThis.fetch = originalFetch
  store?.getState().logout()
})
after(async () => {
  await server?.close()
  if (originalStorage === undefined) delete globalThis.localStorage
  else globalThis.localStorage = originalStorage
})

test('authenticated API calls carry the access token and return actual response data', async () => {
  store.getState().setAuth(tokens)
  globalThis.fetch = async (url, options) => {
    assert.ok(url.endsWith('/api/projects'))
    assert.equal(options.headers.get('Authorization'), 'Bearer test-access')
    return Response.json({ items: [{ id: 'project-1' }] })
  }
  assert.deepEqual(await apiClient('/api/projects'), { items: [{ id: 'project-1' }] })
})

test('401 refreshes tokens once and retries with the new access token', async () => {
  store.getState().setAuth(tokens)
  let requests = 0
  globalThis.fetch = async (url, options) => {
    requests++
    if (url.endsWith('/api/auth/refresh')) {
      assert.equal(JSON.parse(options.body).refreshToken, 'test-refresh')
      return Response.json({ ...tokens, accessToken: 'refreshed-access' })
    }
    if (requests === 1) return new Response(null, { status: 401 })
    assert.equal(options.headers.get('Authorization'), 'Bearer refreshed-access')
    return Response.json({ id: 'persisted-project' })
  }
  assert.deepEqual(await apiClient('/api/projects/one'), { id: 'persisted-project' })
  assert.equal(requests, 3)
  assert.equal(store.getState().tokens.accessToken, 'refreshed-access')
})

test('failed refresh logs out without retrying indefinitely', async () => {
  store.getState().setAuth(tokens)
  let requests = 0
  globalThis.fetch = async () => {
    requests++
    return new Response(null, { status: 401 })
  }
  await assert.rejects(apiClient('/api/projects'), error => error instanceof ApiError && error.status === 401)
  assert.equal(requests, 2)
  assert.equal(store.getState().isAuthenticated, false)
  assert.equal(store.getState().tokens, null)
})

test('forbidden API responses preserve the authenticated session and problem details', async () => {
  store.getState().setAuth(tokens)
  globalThis.fetch = async () => Response.json({ detail: 'Forbidden project' }, { status: 403 })
  await assert.rejects(apiClient('/api/projects/foreign'), error =>
    error instanceof ApiError && error.status === 403 && error.message === 'Forbidden project')
  assert.equal(store.getState().isAuthenticated, true)
})

test('network failure becomes an API error rather than a successful empty result', async () => {
  globalThis.fetch = async () => { throw new Error('Connection refused') }
  await assert.rejects(apiClient('/api/projects'), error => error instanceof ApiError && error.status === 0)
})

test('logout clears tokens and user state', () => {
  store.getState().setAuth(tokens, { id: 'synthetic-user', email: 'user@example.test', displayName: 'Test User' })
  assert.equal(store.getState().isAuthenticated, true)
  store.getState().logout()
  assert.equal(store.getState().tokens, null)
  assert.equal(store.getState().user, null)
  assert.equal(store.getState().isAuthenticated, false)
})
