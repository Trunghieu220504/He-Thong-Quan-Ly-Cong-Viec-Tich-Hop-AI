import { beforeEach, describe, expect, it, vi } from 'vitest'
import { apiClient, type ApiError } from './client.ts'
import { login } from './auth.ts'
import { addProjectMember, archiveProject, getProjects, saveProjectMilestone, updateProjectMemberRole } from './projects.ts'
import { createTask, deleteTask, getTasks, updateTask, updateTaskStatus } from './tasks.ts'
import { getTaskRisk } from './risk.ts'
import { useAuthStore } from '../stores/authStore.ts'

function jsonResponse(body: unknown, status = 200): Response {
  return {
    ok: status >= 200 && status < 300,
    status,
    json: async () => body,
  } as Response
}

describe('web API client', () => {
  beforeEach(() => {
    vi.restoreAllMocks()
    useAuthStore.setState({
      tokens: {
        accessToken: 'access-token',
        accessTokenExpiresAtUtc: '2099-01-01T00:00:00.000Z',
        refreshToken: 'refresh-token',
        refreshTokenExpiresAtUtc: '2099-01-02T00:00:00.000Z',
      },
      isAuthenticated: true,
    })
  })

  it('adds the bearer token and returns JSON responses', async () => {
    const fetchMock = vi.fn().mockResolvedValue(jsonResponse({ ok: true }))
    vi.stubGlobal('fetch', fetchMock)

    await expect(apiClient<{ ok: boolean }>('/api/projects')).resolves.toEqual({ ok: true })

    const request = fetchMock.mock.calls[0]?.[1] as RequestInit
    expect((request.headers as Headers).get('Authorization')).toBe('Bearer access-token')
    expect((request.headers as Headers).get('Content-Type')).toBe('application/json')
  })

  it('exposes ProblemDetails.detail through ApiError', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(jsonResponse({ detail: 'Không có quyền truy cập' }, 403)))

    const request = apiClient('/api/projects/private')
    await expect(request).rejects.toMatchObject({
      name: 'ApiError',
      status: 403,
      message: 'Không có quyền truy cập',
    } satisfies Partial<ApiError>)
  })
})

describe('API modules', () => {
  beforeEach(() => {
    vi.restoreAllMocks()
    useAuthStore.setState({ tokens: null, user: null, isAuthenticated: false })
  })

  it('posts login credentials to the auth endpoint', async () => {
    const tokens = {
      accessToken: 'new-access',
      accessTokenExpiresAtUtc: '2099-01-01T00:00:00.000Z',
      refreshToken: 'new-refresh',
      refreshTokenExpiresAtUtc: '2099-01-02T00:00:00.000Z',
    }
    const fetchMock = vi.fn().mockResolvedValue(jsonResponse(tokens))
    vi.stubGlobal('fetch', fetchMock)

    await expect(login({ email: 'baoanh@example.com', password: 'Password123!' })).resolves.toEqual(tokens)

    expect(fetchMock.mock.calls[0]?.[0]).toContain('/api/auth/login')
    expect(JSON.parse((fetchMock.mock.calls[0][1] as RequestInit).body as string)).toEqual({
      email: 'baoanh@example.com',
      password: 'Password123!',
    })
  })

  it('loads projects and unwraps paged task responses', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(jsonResponse({ items: [], page: 2, pageSize: 5, totalCount: 0 }))
      .mockResolvedValueOnce(jsonResponse({ items: [{ id: 'task-1', title: 'Test', status: 'Todo', priority: 'Low' }], page: 1, pageSize: 100, totalCount: 1 }))
    vi.stubGlobal('fetch', fetchMock)

    await expect(getProjects(2, 5, 'Kế hoạch')).resolves.toMatchObject({ page: 2, pageSize: 5 })
    expect(new URL(fetchMock.mock.calls[0][0]).searchParams.get('search')).toBe('Kế hoạch')
    await expect(getTasks('project-1')).resolves.toHaveLength(1)
    expect(fetchMock.mock.calls[1]?.[0]).toContain('/api/projects/project-1/tasks?page=1&pageSize=100')
  })

  it('uses email for member invitations and the existing project write routes', async () => {
    const fetchMock = vi.fn().mockResolvedValue(jsonResponse(undefined, 204))
    vi.stubGlobal('fetch', fetchMock)
    await addProjectMember('project-1', { email: 'member@example.test', role: 'Viewer' })
    await updateProjectMemberRole('project-1', 'member-1', 'Member')
    await saveProjectMilestone('project-1', {
      name: 'Bàn giao', dueDate: '2026-12-24', status: 'Planned', taskIds: ['task-1'],
    }, 'm1')
    await archiveProject('project-1')
    expect(fetchMock.mock.calls.map(([url, options]) => [new URL(url).pathname, options.method])).toEqual([
      ['/api/projects/project-1/members', 'POST'],
      ['/api/projects/project-1/members/member-1', 'PATCH'],
      ['/api/projects/project-1/milestones/m1', 'PUT'],
      ['/api/projects/project-1', 'DELETE'],
    ])
    expect(JSON.parse(fetchMock.mock.calls[0][1].body)).toEqual({ email: 'member@example.test', role: 'Viewer' })
    expect(JSON.parse(fetchMock.mock.calls[2][1].body)).toMatchObject({ taskIds: ['task-1'] })
  })

  it('sends task creation and status updates to their endpoints', async () => {
    const fetchMock = vi.fn().mockResolvedValue(jsonResponse({ id: 'task-1' }))
    vi.stubGlobal('fetch', fetchMock)

    await createTask('project-1', { title: 'Write tests', priority: 'Low' })
    await updateTaskStatus('task-1', 'Done', 6)

    expect(fetchMock.mock.calls[0]?.[0]).toContain('/api/projects/project-1/tasks')
    expect((fetchMock.mock.calls[0][1] as RequestInit).method).toBe('POST')
    expect(fetchMock.mock.calls[1]?.[0]).toContain('/api/tasks/task-1/status')
    expect(JSON.parse((fetchMock.mock.calls[1][1] as RequestInit).body as string)).toEqual({ status: 'Done', version: 6 })
  })

  it('sends all six task detail fields through PUT before status and assignee patches', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(jsonResponse({
        title: 'Old', description: 'Old description', priority: 'Low',
        dueDate: null, estimatedHours: 12, progressPercent: 45,
        status: 'Todo', assigneeId: 'user-1', version: 6,
      }))
      .mockResolvedValueOnce(jsonResponse({ version: 7 }))
      .mockResolvedValueOnce(jsonResponse({ version: 8 }))
      .mockResolvedValueOnce(jsonResponse({ version: 9 }))
    vi.stubGlobal('fetch', fetchMock)

    const details = {
      title: 'Updated title', description: 'Updated description', priority: 'High' as const,
      dueDate: '2026-12-01T00:00:00Z', estimatedHours: 8, progressPercent: 60,
    }
    await updateTask('task-1', { ...details, version: 6, status: 'InProgress', assigneeId: 'user-2' })

    expect(fetchMock).toHaveBeenCalledTimes(4)
    expect(fetchMock.mock.calls.map(([url, request]) => [url, request.method])).toEqual([
      [expect.stringMatching(/\/api\/tasks\/task-1$/), undefined],
      [expect.stringMatching(/\/api\/tasks\/task-1$/), 'PUT'],
      [expect.stringMatching(/\/api\/tasks\/task-1\/status$/), 'PATCH'],
      [expect.stringMatching(/\/api\/tasks\/task-1\/assignee$/), 'PATCH'],
    ])
    expect(JSON.parse(fetchMock.mock.calls[1][1].body)).toEqual({ ...details, version: 6 })
    expect(JSON.parse(fetchMock.mock.calls[2][1].body)).toEqual({ status: 'InProgress', version: 7 })
    expect(JSON.parse(fetchMock.mock.calls[3][1].body)).toEqual({ assigneeId: 'user-2', version: 8 })
  })

  it('sends the version seen by the editor and stops on a stale PUT', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(jsonResponse({ version: 9, progressPercent: 10, status: 'Todo' }))
      .mockResolvedValueOnce(jsonResponse({ detail: 'Task changed' }, 409))
    vi.stubGlobal('fetch', fetchMock)
    await expect(updateTask('t1', { title: 'Draft', version: 5, status: 'Done' })).rejects.toMatchObject({ status: 409 })
    expect(JSON.parse(fetchMock.mock.calls[1][1].body).version).toBe(5)
    expect(fetchMock).toHaveBeenCalledTimes(2)
  })

  it('stops before assigning when a concurrent write conflicts after the detail save', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(jsonResponse({ version: 4, progressPercent: 10, status: 'Todo' }))
      .mockResolvedValueOnce(jsonResponse({ version: 5 }))
      .mockResolvedValueOnce(jsonResponse({ detail: 'Task changed' }, 409))
    vi.stubGlobal('fetch', fetchMock)
    await expect(updateTask('t1', { version: 4, status: 'Done', assigneeId: 'u2' })).rejects.toMatchObject({ status: 409 })
    expect(JSON.parse(fetchMock.mock.calls[2][1].body)).toEqual({ status: 'Done', version: 5 })
    expect(fetchMock).toHaveBeenCalledTimes(3)
  })

  it('deletes only the selected task without a request body and accepts 204', async () => {
    const fetchMock = vi.fn().mockResolvedValue(jsonResponse(undefined, 204))
    vi.stubGlobal('fetch', fetchMock)
    await deleteTask('task-1')
    expect(fetchMock).toHaveBeenCalledTimes(1)
    const [url, request] = fetchMock.mock.calls[0]
    expect(url).toMatch(/\/api\/tasks\/task-1$/)
    expect(request.method).toBe('DELETE')
    expect(request.body).toBeUndefined()
  })

  it('preserves service errors so task details can show a retry', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(jsonResponse({ detail: 'AI unavailable' }, 503)))

    await expect(getTaskRisk('task-1')).rejects.toMatchObject({ status: 503 })
  })
})

it('downloads authenticated report bytes without JSON parsing', async () => {
  const bytes = new Blob(['report'], {type:'text/csv'})
  const blob = vi.fn().mockResolvedValue(bytes)
  const json = vi.fn()
  vi.stubGlobal('fetch', vi.fn().mockResolvedValue({ok:true,status:200,blob,json}))
  await expect(apiClient('/api/projects/p/reports/weekly?format=csv', {}, false, 'blob')).resolves.toBe(bytes)
  expect(blob).toHaveBeenCalledOnce()
  expect(json).not.toHaveBeenCalled()
})
