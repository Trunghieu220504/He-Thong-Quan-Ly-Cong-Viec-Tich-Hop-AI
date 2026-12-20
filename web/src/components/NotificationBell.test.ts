// @vitest-environment jsdom
import { act, createElement } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, useLocation } from 'react-router-dom'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { NotificationBell } from './NotificationBell.tsx'
import { getNotifications, markAllNotificationsAsRead, markNotificationAsRead } from '../api/notifications.ts'
import { useAuthStore } from '../stores/authStore.ts'
import type { NotificationsResponse } from '../types/notification.ts'

vi.mock('../api/notifications.ts', async (original) => ({
  ...await original<typeof import('../api/notifications.ts')>(),
  getNotifications: vi.fn(), markAllNotificationsAsRead: vi.fn(), markNotificationAsRead: vi.fn(),
}))

const unread = {
  id: 'n1', taskId: 't1', title: 'Việc mới', message: 'Được giao việc', type: 'task_assigned' as const,
  isRead: false, createdAt: '2026-12-01T12:00:00Z',
}
let host: HTMLDivElement
let root: Root
let client: QueryClient
beforeEach(() => {
  globalThis.IS_REACT_ACT_ENVIRONMENT = true
  vi.resetAllMocks()
  host = document.createElement('div')
  document.body.append(host)
  root = createRoot(host)
  client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } })
  useAuthStore.setState({ isAuthenticated: true, tokens: null })
})
afterEach(() => {
  act(() => root.unmount())
  host.remove()
  client.clear()
  useAuthStore.setState({ isAuthenticated: false })
})

async function openBell(data: NotificationsResponse) {
  client.setQueryData(['notifications', useAuthStore.getState().sessionVersion], data)
  function CurrentRoute() {
    return createElement('output', null, useLocation().pathname)
  }
  await act(async () => root.render(createElement(QueryClientProvider, { client },
    createElement(MemoryRouter, {}, createElement(NotificationBell), createElement(CurrentRoute)))))
  const bell = host.querySelector<HTMLButtonElement>('button[aria-expanded]')!
  await act(async () => bell.click())
  return bell
}

function buttonWithText(text: string) {
  const button = Array.from(host.querySelectorAll('button')).find((item) => item.textContent?.includes(text))
  expect(button).toBeDefined()
  return button!
}

it('shows the empty menu without a badge and closes on outside click', async () => {
  const bell = await openBell({ items: [], unreadCount: 0 })
  expect(bell.textContent).toBe('')
  expect(host.querySelector('[role="menu"]')?.textContent).toContain('Không có thông báo nào')
  expect(host.textContent).not.toContain('Đánh dấu đã đọc')
  act(() => { document.body.dispatchEvent(new MouseEvent('mousedown', { bubbles: true })) })
  expect(bell.getAttribute('aria-expanded')).toBe('false')
  expect(host.querySelector('[role="menu"]')).toBeNull()
})

it('marks an unread item, opens its task route and refreshes the badge', async () => {
  const read = { ...unread, id: 'n2', taskId: undefined, title: 'Đã xem', isRead: true }
  const bell = await openBell({ items: [unread, read], unreadCount: 1 })
  expect(bell.textContent).toBe('1')
  await act(async () => buttonWithText(read.title).click())
  expect(markNotificationAsRead).not.toHaveBeenCalled()
  expect(host.querySelector('output')?.textContent).toBe('/')
  vi.mocked(getNotifications).mockResolvedValue({ items: [{ ...unread, isRead: true }, read], unreadCount: 0 })
  await act(async () => buttonWithText(unread.title).click())
  expect(markNotificationAsRead).toHaveBeenCalledOnce()
  expect(markNotificationAsRead).toHaveBeenCalledWith(unread.id)
  expect(host.querySelector('output')?.textContent).toBe(`/tasks/${unread.taskId}`)
  expect(getNotifications).toHaveBeenCalledOnce()
  await vi.waitFor(() => expect(bell.textContent).toBe(''))
})

it('caps the badge at 9+ and clears it after marking all notifications read', async () => {
  const items = Array.from({ length: 12 }, (_, i) => ({ ...unread, id: String(i) }))
  const bell = await openBell({ items, unreadCount: items.length })
  expect(bell.textContent).toBe('9+')
  expect(host.textContent).toContain('12 mới')
  vi.mocked(getNotifications).mockResolvedValue({ items: items.map((item) => ({ ...item, isRead: true })), unreadCount: 0 })
  await act(async () => buttonWithText('Đánh dấu đã đọc').click())
  expect(markAllNotificationsAsRead).toHaveBeenCalledOnce()
  expect(markNotificationAsRead).not.toHaveBeenCalled()
  expect(getNotifications).toHaveBeenCalledOnce()
  await vi.waitFor(() => expect(bell.textContent).toBe(''))
})
