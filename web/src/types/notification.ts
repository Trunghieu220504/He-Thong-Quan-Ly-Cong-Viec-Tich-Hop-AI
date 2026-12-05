export type NotificationType = 'task_assigned' | 'status_changed' | 'task_due_soon' | 'risk_alert' | 'system'

export interface NotificationItem {
  id: string
  title: string
  message: string
  type: NotificationType
  isRead: boolean
  createdAt: string
  taskId?: string
  projectId?: string
}

export type NotificationDto = Omit<NotificationItem, 'type'> & { type: string }

export interface NotificationsResponse {
  items: NotificationItem[]
  unreadCount: number
}
