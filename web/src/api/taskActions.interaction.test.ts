// @vitest-environment jsdom
import { act, createElement } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { TaskDetailModal } from '../components/TaskDetailModal.tsx'
import { ApiError } from './client.ts'
import { deleteTask, updateTask } from './tasks.ts'
import { detachTask, getProjectSprints } from './sprints.ts'
import type { TaskItem } from '../types/task.ts'

vi.mock('./tasks.ts', () => ({ deleteTask: vi.fn(), updateTask: vi.fn() }))
vi.mock('./risk.ts', () => ({ getTaskRisk: async () => null }))
vi.mock('./sprints.ts', () => ({ canDetachTask: true, detachTask: vi.fn(), getProjectSprints: vi.fn() }))

const task: TaskItem = { id: 't1', projectId: 'p1', title: 'Công việc A', version: 5, status: 'Todo', priority: 'Low', createdAt: '' }
let root: Root
let host: HTMLDivElement
let client: QueryClient
const onClose = vi.fn()
beforeEach(() => {
  globalThis.IS_REACT_ACT_ENVIRONMENT = true
  vi.clearAllMocks()
  vi.mocked(getProjectSprints).mockResolvedValue([])
  host = document.createElement('div')
  root = createRoot(host)
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
})
afterEach(() => { act(() => root.unmount()); client.clear() })

async function render(canManage: boolean) {
  await act(async () => root.render(createElement(QueryClientProvider, { client },
    createElement(TaskDetailModal, { task, isOpen: true, members: [], canManage, onClose }))))
  return Array.from(host.querySelectorAll('button')).find((button) => button.textContent === 'Xóa công việc')
}

it('hides deletion from a member who can edit tasks', async () => {
  expect(await render(false)).toBeUndefined()
})

it('detaches only the selected sprint membership and keeps the task on the board', async () => {
  const key = ['sprints', task.projectId]
  const memberships = [
    { id: 's1', name: 'Sprint A', status: 'Active' as const, tasks: [{ taskId: task.id }] },
    { id: 's2', name: 'Sprint B', status: 'Active' as const, tasks: [{ taskId: 'another' }] },
  ]
  client.setQueryData(key, memberships)
  vi.mocked(getProjectSprints).mockResolvedValueOnce(memberships).mockResolvedValue([])
  client.setQueryData(['tasks', task.projectId], [task])
  await render(true)
  const buttons = Array.from(host.querySelectorAll('button')).filter((button) => button.textContent === 'Gỡ khỏi Sprint')
  expect(buttons).toHaveLength(1)
  vi.spyOn(window, 'confirm').mockReturnValue(true)
  await act(async () => buttons[0].click())
  expect(detachTask).toHaveBeenCalledWith('s1', task.id)
  expect(deleteTask).not.toHaveBeenCalled()
  expect(client.getQueryData(key)).toEqual([])
  expect(client.getQueryData(['tasks', task.projectId])).toEqual([task])
})

it('requires confirmation and removes only the deleted task from the board', async () => {
  client.setQueryData(['tasks', task.projectId], [task, { ...task, id: 't2' }])
  const button = await render(true)
  expect(button).toBeDefined()
  const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
  await act(async () => button!.click())
  expect(deleteTask).not.toHaveBeenCalled()
  confirm.mockReturnValue(true)
  await act(async () => button!.click())
  expect(deleteTask).toHaveBeenCalledWith(task.id)
  expect(client.getQueryData(['tasks', task.projectId])).toEqual([{ ...task, id: 't2' }])
  expect(onClose).toHaveBeenCalledOnce()
})

it('keeps the editor open on 409 and requires reopening the refreshed task before saving', async () => {
  vi.mocked(updateTask).mockRejectedValueOnce(new ApiError(409, 'Conflict'))
  const invalidate = vi.spyOn(client, 'invalidateQueries')
  await render(false)
  await act(async () => host.querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true })))
  expect(updateTask).toHaveBeenCalledWith(task.id, expect.objectContaining({ version: 5 }))
  expect(host.querySelector('[role="alert"]')?.textContent).toContain('mở lại')
  expect(host.querySelector<HTMLButtonElement>('button[type="submit"]')?.disabled).toBe(true)
  expect(onClose).not.toHaveBeenCalled()
  expect(invalidate).toHaveBeenCalledWith({ queryKey: ['tasks', task.projectId] })
})

it('saves zero hours, fractional progress disallowed by the field, labels and a completed child', async () => {
  await render(false)
  const add = Array.from(host.querySelectorAll('button')).find(button => button.textContent === 'Thêm việc con')!
  await act(async () => add.click())
  const form = host.querySelector('form')!
  const input = (name: string) => form.elements.namedItem(name) as HTMLInputElement
  input('hours').value = '0'
  input('progress').value = '12.5'
  expect(input('progress').validity.stepMismatch).toBe(true)
  input('progress').value = '40'
  input('labels').value = ' QA, qa, web '
  input('childTitle-0').value = 'Kiểm tra giao diện'
  input('childDone-0').checked = true
  await act(async () => form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true })))
  expect(updateTask).toHaveBeenCalledWith(task.id, expect.objectContaining({
    estimatedHours: 0, progressPercent: 40, labels: ['qa', 'web'],
    subtasks: [{ title: 'Kiểm tra giao diện', done: true }],
  }))
})
