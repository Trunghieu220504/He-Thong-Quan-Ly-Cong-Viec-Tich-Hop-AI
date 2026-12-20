import { afterEach, expect, it, vi } from 'vitest'
import { attachTask, changeSprintState, detachTask, getSprintHistory, getSprintWorkload, saveSprint } from './sprints.ts'

afterEach(() => vi.unstubAllGlobals())

it('uses the shipped sprint routes and handles a successful transition with no response body', async () => {
  const fetch = vi.fn().mockImplementation(async (url: string) => {
    if (url.endsWith('/start')) return new Response(null, { status: 200, headers: { 'content-length': '0' } })
    return new Response(null, { status: 204 })
  })
  vi.stubGlobal('fetch', fetch)
  await saveSprint('project-1', { name: 'Sprint 7', goal: null, startDate: null, endDate: null })
  await changeSprintState('sprint-1', 'start')
  await attachTask('sprint-1', 'task-1')
  await detachTask('sprint-1', 'task-1')
  expect(fetch.mock.calls.map(([url, options]) => [new URL(url).pathname, options.method])).toEqual([
    ['/api/projects/project-1/sprints', 'POST'],
    ['/api/sprints/sprint-1/start', 'POST'],
    ['/api/sprints/sprint-1/tasks', 'POST'],
    ['/api/sprints/sprint-1/tasks/task-1', 'DELETE'],
  ])
})

it('reads workload and sends the selected time zone and cutoff for burndown', async () => {
  const fetch = vi.fn()
    .mockResolvedValueOnce(Response.json({ assignees: [{ assigneeId: null, remainingHours: null }] }))
    .mockResolvedValueOnce(Response.json({ points: [], scopeChanges: [] }))
  vi.stubGlobal('fetch', fetch)
  await expect(getSprintWorkload('sprint-1')).resolves.toMatchObject({ assignees: [{ remainingHours: null }] })
  await getSprintHistory('sprint-1', 'Asia/Ho_Chi_Minh', '2026-12-20T16:30:00.000Z')
  const query = new URL(fetch.mock.calls[1][0]).searchParams
  expect(query.get('timeZone')).toBe('Asia/Ho_Chi_Minh')
  expect(query.get('asOf')).toBe('2026-12-20T16:30:00.000Z')
})
