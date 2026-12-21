import { HttpError, HubConnectionBuilder } from '@microsoft/signalr'
import { refreshAccessToken } from './client.ts'
import { useAuthStore } from '../stores/authStore.ts'
import type { NotificationDto } from '../types/notification.ts'

const reconnectDelays = [0, 2000, 5000, 10000, 30000]

function isUnauthorized(error: unknown) {
  // SignalR wraps negotiation errors and keeps the HTTP status in the message.
  return (error instanceof HttpError && error.statusCode === 401)
    || (error instanceof Error && /status code (?:returned from negotiate )?'401'/i.test(error.message))
}

export function startNotificationHub(
  url: string,
  sessionVersion: number,
  onNotification: (dto: NotificationDto) => void,
  onReconnected?: () => void,
) {
  let stopped = false
  let lastToken = ''
  let refreshOnNextAttempt = false
  let authRetryUsed = false

  function isActive() {
    const state = useAuthStore.getState()
    return !stopped && state.isAuthenticated && state.sessionVersion === sessionVersion
  }

  function scheduleAuthRetry() {
    if (!isActive() || authRetryUsed) return false
    authRetryUsed = true
    refreshOnNextAttempt = true
    return true
  }

  const connection = new HubConnectionBuilder()
    .withUrl(url, {
      withCredentials: false,
      accessTokenFactory: async () => {
        if (isActive() && refreshOnNextAttempt) {
          refreshOnNextAttempt = false
          await refreshAccessToken(lastToken, sessionVersion)
        }
        const token = useAuthStore.getState().tokens?.accessToken
        if (!isActive() || !token) throw new Error('Phiên đăng nhập đã kết thúc.')
        lastToken = token
        return token
      },
    })
    .withAutomaticReconnect({
      nextRetryDelayInMilliseconds: ({ previousRetryCount, retryReason }) => {
        if (!isActive()) return null
        if (isUnauthorized(retryReason)) return scheduleAuthRetry() ? 0 : null
        return reconnectDelays[previousRetryCount] ?? null
      },
    })
    .build()

  connection.on('notificationReceived', (dto: NotificationDto) => {
    if (isActive()) onNotification(dto)
  })
  connection.onreconnected(() => {
    authRetryUsed = false
    if (isActive()) onReconnected?.()
  })

  async function start() {
    try {
      await connection.start()
    } catch (error) {
      if (!isUnauthorized(error) || !scheduleAuthRetry()) return
      await connection.start()
    }
    authRetryUsed = false
  }

  // Polling remains active if the hub is unavailable.
  void start().catch(() => {})
  return () => {
    stopped = true
    void connection.stop().catch(() => {})
  }
}
