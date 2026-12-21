import { useEffect, useRef } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { API_BASE_URL, IS_MOCK } from '../api/client.ts'
import { getNotifications, toNotificationItem } from '../api/notifications.ts'
import { useAuthStore } from '../stores/authStore.ts'
import { toast } from '../stores/toastStore.ts'
import { startNotificationHub } from '../api/notificationHub.ts'
import type { NotificationItem } from '../types/notification.ts'

// Cấu hình URL SignalR Hub cho Notifications
const HUB_URL = import.meta.env.VITE_NOTIFICATION_HUB_URL || `${API_BASE_URL.replace(/\/$/, '')}/hubs/notifications`

export function useNotificationSync() {
  const queryClient = useQueryClient()
  const isAuthenticated = useAuthStore((state) => state.isAuthenticated)
  const sessionVersion = useAuthStore((state) => state.sessionVersion)
  const hasToken = useAuthStore((state) => !!state.tokens?.accessToken)
  const seenNotificationIdsRef = useRef<Set<string>>(new Set())
  const isInitialLoadRef = useRef(true)

  // Polling 30 giây theo đúng yêu cầu Jira PMS-159 (TanStack Query refetchInterval)
  const { data, isLoading, refetch } = useQuery({
    queryKey: ['notifications', isAuthenticated ? sessionVersion : null],
    queryFn: getNotifications,
    enabled: isAuthenticated,
    refetchInterval: 30000, // 30 giây tự động poll một lần
    refetchIntervalInBackground: true,
  })

  useEffect(() => {
    seenNotificationIdsRef.current = new Set()
    isInitialLoadRef.current = true
  }, [isAuthenticated, sessionVersion])

  useEffect(() => {
    if (!isAuthenticated || !data) return
    const seen = seenNotificationIdsRef.current
    for (const item of data.items) {
      if (!isInitialLoadRef.current && !item.isRead && !seen.has(item.id)) {
        triggerToastForNotification(item)
      }
      seen.add(item.id)
    }
    isInitialLoadRef.current = false
  }, [data, isAuthenticated, sessionVersion])

  useEffect(() => {
    if (IS_MOCK || !isAuthenticated || !hasToken) return
    const refresh = () => { void queryClient.invalidateQueries({ queryKey: ['notifications', sessionVersion] }) }
    return startNotificationHub(HUB_URL, sessionVersion, (dto) => {
      const item = toNotificationItem(dto)
      const seen = seenNotificationIdsRef.current
      if (!item.isRead && !seen.has(item.id)) triggerToastForNotification(item)
      seen.add(item.id)
      refresh()
    }, refresh)
  }, [isAuthenticated, hasToken, sessionVersion, queryClient])

  return {
    notifications: data?.items || [],
    unreadCount: data?.unreadCount ?? (data?.items ? data.items.filter((i) => !i.isRead).length : 0),
    isLoading,
    refetch,
  }
}

function triggerToastForNotification(item: NotificationItem) {
  if (item.type === 'risk_alert') {
    toast.warning(item.title, item.message)
  } else if (item.type === 'status_changed') {
    toast.info(item.title, item.message)
  } else if (item.type === 'task_assigned') {
    toast.success(item.title, item.message)
  } else {
    toast.info(item.title, item.message)
  }
}
