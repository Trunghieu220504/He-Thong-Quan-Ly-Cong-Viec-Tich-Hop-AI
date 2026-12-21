// @vitest-environment jsdom
import { act, createElement } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { HttpError } from '@microsoft/signalr'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { getNotifications } from '../api/notifications.ts'
import { useAuthStore } from '../stores/authStore.ts'
import { toast } from '../stores/toastStore.ts'
import type { NotificationDto, NotificationItem } from '../types/notification.ts'
import { useNotificationSync } from './useNotificationSync.ts'

const transport = vi.hoisted(() => ({
  start: vi.fn<() => Promise<void>>(),
  stop: vi.fn(async () => {}),
  handlers: [] as Array<(dto: NotificationDto) => void>,
  reconnectHandlers: [] as Array<() => void>,
  token: undefined as (() => Promise<string>) | undefined,
}))

// Exercise the real hook and hub, replacing only the SignalR transport.
vi.mock('@microsoft/signalr', async (original) => ({
  ...await original<typeof import('@microsoft/signalr')>(),
  HubConnectionBuilder: class {
    withUrl(_url: string, options: { accessTokenFactory: () => Promise<string> }) {
      transport.token = options.accessTokenFactory
      return this
    }
    withAutomaticReconnect() { return this }
    build() {
      return {
        start: transport.start, stop: transport.stop,
        onreconnected(callback: () => void) { transport.reconnectHandlers.push(callback) },
        on(event: string, callback: (dto: NotificationDto) => void) {
          expect(event).toBe('notificationReceived')
          transport.handlers.push(callback)
        },
      }
    }
  },
}))
vi.mock('../api/notifications.ts', async (original) => ({
  ...await original<typeof import('../api/notifications.ts')>(), getNotifications: vi.fn(),
}))

const tokens = { accessToken: 'initial', refreshToken: 'refresh', accessTokenExpiresAtUtc: '', refreshTokenExpiresAtUtc: '' }
const item: NotificationItem = {
  id: 'old', type: 'task_assigned', isRead: false, title: 'Được giao việc', message: 'Chi tiết', createdAt: '',
}
let root: Root
let client: QueryClient
let host: HTMLDivElement

function Probe() {
  const { unreadCount, notifications } = useNotificationSync()
  return createElement('span', null, unreadCount, '/', notifications.map((n) => n.id).join(','))
}
async function mount() {
  await act(async () => root.render(createElement(QueryClientProvider, { client }, createElement(Probe))))
  await act(async () => { await vi.advanceTimersByTimeAsync(1) })
}

beforeEach(() => {
  globalThis.IS_REACT_ACT_ENVIRONMENT = true
  vi.useFakeTimers()
  vi.clearAllMocks()
  transport.handlers.length = 0
  transport.reconnectHandlers.length = 0
  transport.start.mockReset().mockResolvedValue(undefined)
  vi.spyOn(toast, 'success').mockReturnValue('toast')
  useAuthStore.getState().setAuth(tokens)
  vi.mocked(getNotifications).mockResolvedValue({ items: [item], unreadCount: 1 })
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  host = document.createElement('div')
  root = createRoot(host)
})
afterEach(() => {
  act(() => root.unmount())
  client.clear()
  useAuthStore.getState().logout()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

it('silences initial history and shows a new unread notification once across hub replay and polling', async () => {
  await mount()
  expect(host.textContent).toBe('1/old')
  expect(toast.success).not.toHaveBeenCalled()
  const fresh = { ...item, id: 'new' }
  vi.mocked(getNotifications).mockResolvedValue({ items: [fresh, item], unreadCount: 2 })
  await act(async () => {
    transport.handlers[0]({ ...fresh, type: 'TaskAssigned' })
    transport.handlers[0]({ ...fresh, type: 'TaskAssigned' })
    await vi.advanceTimersByTimeAsync(30_001)
  })
  expect(host.textContent).toBe('2/new,old')
  expect(toast.success).toHaveBeenCalledWith(item.title, item.message)
  expect(toast.success).toHaveBeenCalledOnce()
})

it('keeps polling every 30 seconds when the hub is offline', async () => {
  transport.start.mockRejectedValue(new Error('offline'))
  await mount()
  vi.mocked(getNotifications).mockResolvedValue({ items: [{ ...item, id: 'polled' }], unreadCount: 1 })
  await act(async () => { await vi.advanceTimersByTimeAsync(30_001) })
  expect(getNotifications).toHaveBeenCalledTimes(2)
  expect(host.textContent).toBe('1/polled')
  expect(toast.success).toHaveBeenCalledOnce()
})

it('refreshes after a 401 negotiation and uses the new token for the retry', async () => {
  const usedTokens: string[] = []
  transport.start.mockImplementation(async () => {
    usedTokens.push(await transport.token!())
    if (usedTokens.length === 1) throw new HttpError('unauthorized', 401)
  })
  const fetch = vi.fn().mockResolvedValue(Response.json({ ...tokens, accessToken: 'renewed' }))
  vi.stubGlobal('fetch', fetch)
  await mount()
  expect(usedTokens).toEqual(['initial', 'renewed'])
  expect(fetch).toHaveBeenCalledOnce()
  expect(fetch.mock.calls[0][0]).toMatch(/\/api\/auth\/refresh$/)
})

it('reloads persisted notifications immediately after reconnecting', async () => {
  await mount()
  vi.mocked(getNotifications).mockResolvedValue({ items: [{ ...item, id: 'missed' }, item], unreadCount: 2 })

  await act(async () => {
    transport.reconnectHandlers[0]()
    await vi.advanceTimersByTimeAsync(1)
  })

  expect(getNotifications).toHaveBeenCalledTimes(2)
  expect(host.textContent).toBe('2/missed,old')
  expect(toast.success).toHaveBeenCalledOnce()
})

it('stops the old connection and isolates notification history when the session changes', async () => {
  await mount()
  const oldHandler = transport.handlers[0]
  vi.mocked(getNotifications).mockResolvedValue({ items: [], unreadCount: 0 })
  await act(async () => { useAuthStore.getState().setAuth({ ...tokens, accessToken: 'other' }) })
  await act(async () => { await vi.advanceTimersByTimeAsync(1) })
  expect(transport.stop).toHaveBeenCalledOnce()
  expect(transport.start).toHaveBeenCalledTimes(2)
  expect(host.textContent).toBe('0/')
  oldHandler({ ...item, id: 'late' })
  expect(toast.success).not.toHaveBeenCalled()
  await act(async () => { transport.handlers[1](item) })
  expect(toast.success).toHaveBeenCalledOnce()
  await act(async () => { useAuthStore.getState().logout() })
  expect(transport.stop).toHaveBeenCalledTimes(2)
  expect(host.textContent).toBe('0/')
})
