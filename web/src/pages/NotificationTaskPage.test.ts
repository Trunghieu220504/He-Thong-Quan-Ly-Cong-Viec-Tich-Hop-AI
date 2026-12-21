// @vitest-environment jsdom
import { act, createElement } from 'react'
import { createRoot } from 'react-dom/client'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { afterEach, expect, it, vi } from 'vitest'
import { ApiError } from '../api/client.ts'
import { getProject } from '../api/projects.ts'
import { getTaskRisk } from '../api/risk.ts'
import { getTaskById } from '../api/tasks.ts'
import { NotificationTaskPage } from './NotificationTaskPage.tsx'

vi.mock('../api/projects.ts', () => ({ getProject: vi.fn() }))
vi.mock('../api/risk.ts', () => ({ getTaskRisk: vi.fn() }))
vi.mock('../api/tasks.ts', async original => ({ ...await original<typeof import('../api/tasks.ts')>(), getTaskById: vi.fn() }))

let unmount: (() => void) | undefined
afterEach(() => { unmount?.(); vi.resetAllMocks() })

async function mount() {
  globalThis.IS_REACT_ACT_ENVIRONMENT = true
  const node = document.createElement('div')
  const root = createRoot(node)
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  unmount = () => { act(() => root.unmount()); client.clear() }
  await act(async () => root.render(createElement(QueryClientProvider, { client },
    createElement(MemoryRouter, { initialEntries: ['/tasks/task-1'] },
      createElement(Routes, null, createElement(Route, { path: '/tasks/:taskId', element: createElement(NotificationTaskPage) }))))))
  return node
}

it('keeps the task open when AI is unavailable and retries the prediction', async () => {
  vi.mocked(getTaskById).mockResolvedValue({
    id: 'task-1', projectId: 'project-1', title: 'Kiểm tra bản dựng', status: 'Todo', priority: 'Low', createdAt: '',
  })
  vi.mocked(getProject).mockResolvedValue({
    id: 'project-1', name: 'Dự án', myRole: 'Viewer', ownerId: 'owner', createdAt: '', members: [],
  })
  vi.mocked(getTaskRisk)
    .mockRejectedValueOnce(new ApiError(503, 'AI unavailable'))
    .mockResolvedValueOnce({ taskId: 'task-1', risk: 'high', source: 'ai' })
  const node = await mount()
  await vi.waitFor(() => expect(node.textContent).toContain('Không thể tải dự đoán'))
  expect(node.querySelector<HTMLInputElement>('#task-detail-title')?.value).toBe('Kiểm tra bản dựng')
  const retry = Array.from(node.querySelectorAll('button')).find(button => button.textContent === 'Thử lại dự đoán')!
  await act(async () => retry.click())
  await vi.waitFor(() => expect(node.textContent).toContain('Rủi ro cao'))
})

it('shows the unavailable task state when access is revoked', async () => {
  vi.mocked(getTaskById).mockRejectedValue(new ApiError(403, 'Forbidden'))
  const node = await mount()
  await vi.waitFor(() => expect(node.textContent).toContain('bạn không còn quyền xem'))
  expect(getProject).not.toHaveBeenCalled()
  expect(getTaskRisk).not.toHaveBeenCalled()
})
