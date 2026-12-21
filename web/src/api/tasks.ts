import { apiClient, IS_MOCK } from './client.ts'
import { mockService } from './mockData.ts'
import type { CreateTaskRequest, TaskItem, TaskStatus } from '../types/task.ts'

interface PagedTasksResponse {
  items: TaskItem[]
  page: number
  pageSize: number
  totalCount: number
}

export interface TaskFilters {
  search?: string
  status?: TaskStatus
  label?: string
  assigneeId?: string
  priority?: TaskItem['priority']
}

export async function getTaskPage(projectId: string, page: number, pageSize: number, filters: TaskFilters = {}): Promise<PagedTasksResponse> {
  if (IS_MOCK) return mockService.getTaskPage(projectId, page, pageSize, filters)
  const params = new URLSearchParams({ page: String(page), pageSize: String(pageSize) })
  for (const [key, value] of Object.entries(filters)) {
    if (value) params.set(key, value)
  }
  const response = await apiClient<PagedTasksResponse | TaskItem[]>(`/api/projects/${projectId}/tasks?${params}`)
  return Array.isArray(response) ? { items: response, page, pageSize, totalCount: response.length } : response
}

export async function getTasks(projectId: string, page = 1, pageSize = 100, status?: TaskStatus) {
  return (await getTaskPage(projectId, page, pageSize, { status })).items
}

export async function getTaskById(taskId: string): Promise<TaskItem> {
  if (IS_MOCK) {
    const task = mockService.getTaskById(taskId)
    if (task) return task
  }

  return apiClient<TaskItem>(`/api/tasks/${taskId}`)
}

export async function createTask(projectId: string, data: CreateTaskRequest): Promise<TaskItem> {
  if (IS_MOCK) {
    return mockService.createTask(projectId, data)
  }

  return apiClient<TaskItem>(`/api/projects/${projectId}/tasks`, {
    method: 'POST',
    body: JSON.stringify(data),
  })
}

export async function deleteTask(taskId: string): Promise<void> {
  if (IS_MOCK) return mockService.deleteTask(taskId)
  await apiClient<void>(`/api/tasks/${taskId}`, { method: 'DELETE' })
}

export async function updateTaskStatus(taskId: string, status: TaskStatus, version?: number) {
  if (IS_MOCK) return mockService.updateTask(taskId, { status, version })
  requireTaskVersion(version)

  return apiClient<TaskItem>(`/api/tasks/${taskId}/status`, {
    method: 'PATCH',
    body: JSON.stringify({ status, version }),
  })
}

export async function updateTaskAssignee(taskId: string, assigneeId?: string, version?: number) {
  if (IS_MOCK) return mockService.updateTask(taskId, { assigneeId, version })
  requireTaskVersion(version)

  return apiClient<TaskItem>(`/api/tasks/${taskId}/assignee`, {
    method: 'PATCH',
    body: JSON.stringify({ assigneeId: assigneeId ?? null, version }),
  })
}

/**
 * PMS-158: Cập nhật chi tiết task (kết hợp status, assignee và các trường mở rộng)
 */
export async function updateTask(taskId: string, data: Partial<TaskItem>): Promise<void> {
  if (IS_MOCK) {
    mockService.updateTask(taskId, data)
    return
  }

  const version = requireTaskVersion(data.version)
  // PUT replaces all details; preserve fields that the modal does not edit.
  const current = await getTaskById(taskId)
  const progressPercent = data.progressPercent ?? current.progressPercent
  if (progressPercent === undefined || progressPercent === null) {
    throw new Error('Không thể lưu: thiếu dữ liệu tiến độ hiện tại.')
  }
  let saved = await apiClient<TaskItem>(`/api/tasks/${taskId}`, {
    method: 'PUT',
    body: JSON.stringify({
      title: data.title ?? current.title,
      description: 'description' in data ? data.description ?? null : current.description ?? null,
      priority: data.priority ?? current.priority,
      dueDate: 'dueDate' in data ? data.dueDate ?? null : current.dueDate ?? null,
      estimatedHours: data.estimatedHours === undefined ? current.estimatedHours ?? null : data.estimatedHours,
      progressPercent,
      labels: data.labels,
      subtasks: data.subtasks,
      version,
    }),
  })

  // Cập nhật status nếu có
  if (data.status !== undefined && data.status !== current.status) {
    saved = await updateTaskStatus(taskId, data.status, saved?.version)
  }

  // Cập nhật assignee nếu có
  if ('assigneeId' in data && (data.assigneeId ?? null) !== (current.assigneeId ?? null)) {
    await updateTaskAssignee(taskId, data.assigneeId, saved?.version)
  }
}

function requireTaskVersion(version: number | undefined): number {
  if (version === undefined || !Number.isInteger(version) || version < 1) {
    throw new Error('Không thể lưu: hãy mở lại công việc để tải phiên bản hiện tại.')
  }
  return version
}
