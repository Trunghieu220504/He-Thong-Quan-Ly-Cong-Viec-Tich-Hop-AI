// @vitest-environment jsdom
import { act, createElement } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { ApiError } from './client.ts'
import { getTaskPage, updateTaskStatus } from './tasks.ts'
import { ProjectDashboardPage } from '../pages/ProjectDashboardPage.tsx'
import { ProjectBoardPage } from '../pages/ProjectBoardPage.tsx'

const { getProject, getProjects, getProjectDashboard } = vi.hoisted(() => ({
  getProject: vi.fn(), getProjects: vi.fn(), getProjectDashboard: vi.fn(),
}))
vi.mock('./projects.ts', () => ({ getProject, getProjects }))
vi.mock('./dashboard.ts', () => ({ getProjectDashboard }))
vi.mock('./tasks.ts', () => ({ getTaskPage: vi.fn(async () => ({ items: [], page: 1, pageSize: 20, totalCount: 0 })), updateTaskStatus: vi.fn() }))

let container: HTMLDivElement
let root: Root
let client: QueryClient
async function flush() { await act(async () => { await new Promise((resolve) => setTimeout(resolve, 30)) }) }
async function click(label: string) {
  const button = Array.from(container.querySelectorAll('button')).find((item) => item.textContent === label)
  expect(button).toBeDefined()
  await act(async () => { button!.click() })
  await flush()
}
beforeEach(() => {
  vi.clearAllMocks()
  globalThis.IS_REACT_ACT_ENVIRONMENT = true
  container = document.createElement('div')
  document.body.append(container)
  root = createRoot(container)
  client = new QueryClient({ defaultOptions: { queries: { retry: false, gcTime: 0 } } })
})
afterEach(() => { act(() => root.unmount()); client.clear(); container.remove() })
async function render(path: string) {
  await act(async () => root.render(createElement(QueryClientProvider, { client },
    createElement(MemoryRouter, { initialEntries: [path], future: { v7_startTransition: true, v7_relativeSplatPath: true } },
      createElement(Routes, null,
        createElement(Route, { path: '/projects/:projectId', element: createElement(ProjectBoardPage) }),
        createElement(Route, { path: '/dashboard', element: createElement(ProjectDashboardPage) }),
        createElement(Route, { path: '/projects/:projectId/dashboard', element: createElement(ProjectDashboardPage) }),
      )))))
  await flush()
}

it('refreshes both the project and report when the refresh button is clicked', async () => {
  getProject.mockResolvedValue({ name: 'Dự án A' })
  getProjectDashboard.mockResolvedValue({ projectId: 'a', generatedAtUtc: '2026-11-18T00:00:00Z', tasks: { total: 0, todo: 0, inProgress: 0, done: 0, overdue: 0, completionPercent: 0 }, byAssignee: [], activeSprint: null })
  await render('/projects/a/dashboard')
  expect(getProject).toHaveBeenCalledTimes(1)
  expect(getProjectDashboard).toHaveBeenCalledTimes(1)
  await click('Làm mới')
  expect(getProject).toHaveBeenCalledTimes(2)
  expect(getProjectDashboard).toHaveBeenCalledTimes(2)
})

it('shows the server-wide totals and active sprint on a board with no visible tasks', async () => {
  getProject.mockResolvedValue({ id: 'a', name: 'Dự án A', myRole: 'Viewer', members: [] })
  getProjectDashboard.mockResolvedValue({
    tasks: { total: 240, done: 60, completionPercent: 25 },
    activeSprint: { name: 'Sprint tháng 12', totalTasks: 12, completedTasks: 4 },
  })
  await render('/projects/a')
  expect(getProjectDashboard).toHaveBeenCalledWith('a')
  expect(container.textContent).toContain('Sprint tháng 12 · 4/12 việc hoàn thành')
  expect(container.textContent).toContain('60/240 việc hoàn thành (25%)')
})

it('navigates project picker pages and links to the selected report', async () => {
  getProjects.mockImplementation(async (page: number) => ({ items: [{ id: String(page), name: `Dự án ${page}` }], page, pageSize: 1, totalCount: 2 }))
  await render('/dashboard')
  expect(container.textContent).toContain('Dự án 1')
  expect(Array.from(container.querySelectorAll('button')).find((button) => button.textContent === 'Trang trước')?.disabled).toBe(true)
  await click('Trang sau')
  expect(getProjects).toHaveBeenCalledWith(2)
  expect(container.textContent).toContain('Dự án 2')
  expect(container.querySelector('a[href="/projects/2/dashboard"]')).not.toBeNull()
  expect(Array.from(container.querySelectorAll('button')).find((button) => button.textContent === 'Trang sau')?.disabled).toBe(true)
  await click('Trang trước')
  expect(container.textContent).toContain('Dự án 1')
})

it('sends the displayed task version and refreshes the board after a status conflict', async () => {
  const task = { id: 't1', projectId: 'a', title: 'Review', status: 'Todo' as const,
    priority: 'Low' as const, createdAt: '', version: 4 }
  getProject.mockResolvedValue({ id: 'a', name: 'Dự án A', myRole: 'Owner', members: [] })
  getProjectDashboard.mockResolvedValue({ tasks: { total: 1, done: 0, completionPercent: 0 }, activeSprint: null })
  const firstPage = { items: [task], page: 1, pageSize: 20, totalCount: 1 }
  vi.mocked(getTaskPage).mockResolvedValueOnce(firstPage).mockResolvedValueOnce({
    ...firstPage, items: [{ ...task, status: 'InProgress', version: 5 }],
  })
  vi.mocked(updateTaskStatus).mockRejectedValueOnce(new ApiError(409, 'Conflict'))
  await render('/projects/a')
  await click('Danh sách việc (Backlog/List)')
  const select = container.querySelector<HTMLSelectElement>('tbody select')!
  await act(async () => {
    select.value = 'Done'
    select.dispatchEvent(new Event('change', { bubbles: true }))
  })
  await flush()
  expect(updateTaskStatus).toHaveBeenCalledOnce()
  expect(updateTaskStatus).toHaveBeenCalledWith('t1', 'Done', 4)
  expect(container.textContent).toContain('Công việc đã thay đổi')
  expect(select.value).toBe('InProgress')
})

it('requests the next task page and resets to the first page after searching', async () => {
  getProject.mockResolvedValue({ id: 'a', name: 'Dự án A', myRole: 'Viewer', members: [] })
  getProjectDashboard.mockResolvedValue({ tasks: { total: 125, done: 0, completionPercent: 0 } })
  vi.mocked(getTaskPage).mockImplementation(async (_, page, pageSize, filters) => ({
    items: [], page, pageSize, totalCount: filters?.search ? 1 : 125,
  }))
  await render('/projects/a')
  await click('Trang sau')
  expect(getTaskPage).toHaveBeenLastCalledWith('a', 2, 20, expect.anything())
  const search = container.querySelector<HTMLInputElement>('.board-search-input')!
  await act(async () => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(search, 'kiểm tra')
    search.dispatchEvent(new Event('input', { bubbles: true }))
  })
  await act(async () => { await new Promise(resolve => setTimeout(resolve, 350)) })
  await flush()
  expect(getTaskPage).toHaveBeenLastCalledWith('a', 1, 20, expect.objectContaining({ search: 'kiểm tra' }))
  expect(container.textContent).toContain('Trang 1/1 · 1 công việc')
})
