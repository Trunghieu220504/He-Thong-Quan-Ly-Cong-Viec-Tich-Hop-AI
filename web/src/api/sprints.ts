import { apiClient, IS_MOCK } from './client.ts'

export interface ProjectSprint {
  id: string
  name: string
  goal?: string | null
  startDate?: string | null
  endDate?: string | null
  status: 'Planned' | 'Active' | 'Completed'
  tasks: { taskId: string }[]
}

export interface SprintForm {
  name: string
  goal: string | null
  startDate: string | null
  endDate: string | null
}

export interface SprintWorkload {
  assignees: { assigneeId: string | null; tasks: number; remainingTasks: number; remainingHours: number | null; workItemsWithUnknownHours: number }[]
  asOfUtc: string
}

export interface SprintHistory {
  points: { date: string; remaining: number; completed: number; total: number }[]
  scopeChanges: { observedAtUtc: string; taskId: string; reason: 'TaskAdded' | 'TaskRemoved' | 'TaskDeleted'; total: number }[]
  asOfUtc: string
  timeZone: string
}

export async function getProjectSprints(projectId: string): Promise<ProjectSprint[]> {
  if (IS_MOCK) return []
  return apiClient<ProjectSprint[]>(`/api/projects/${projectId}/sprints`)
}

const detachRoute: string = import.meta.env.VITE_SPRINT_DETACH_PATH || '/api/sprints/{sprintId}/tasks/{taskId}'
export const canDetachTask = !IS_MOCK && detachRoute.startsWith('/api/sprints/')
  && detachRoute.includes('{sprintId}') && detachRoute.includes('{taskId}')

export async function detachTask(sprintId: string, taskId: string): Promise<void> {
  if (!canDetachTask) throw new Error('API gỡ công việc khỏi Sprint chưa sẵn sàng.')
  const path = detachRoute.replace('{sprintId}', encodeURIComponent(sprintId)).replace('{taskId}', encodeURIComponent(taskId))
  await apiClient<void>(path, { method: 'DELETE' })
}

export function saveSprint(projectId: string, data: SprintForm, sprintId?: string) {
  return apiClient(sprintId ? `/api/sprints/${sprintId}` : `/api/projects/${projectId}/sprints`, {
    method: sprintId ? 'PUT' : 'POST', body: JSON.stringify(data),
  })
}

export function deleteSprint(sprintId: string) {
  return apiClient<void>(`/api/sprints/${sprintId}`, { method: 'DELETE' })
}

export function changeSprintState(sprintId: string, operation: 'start' | 'complete') {
  return apiClient<void>(`/api/sprints/${sprintId}/${operation}`, { method: 'POST' })
}

export function attachTask(sprintId: string, taskId: string) {
  return apiClient<unknown>(`/api/sprints/${sprintId}/tasks`, { method: 'POST', body: JSON.stringify({ taskId }) })
}

export function getSprintWorkload(sprintId: string) {
  return apiClient<SprintWorkload>(`/api/sprints/${sprintId}/workload`)
}

export function getSprintHistory(sprintId: string, timeZone: string, asOf?: string) {
  const query = new URLSearchParams({ timeZone })
  if (asOf) query.set('asOf', asOf)
  return apiClient<SprintHistory>(`/api/sprints/${sprintId}/burndown/history?${query}`)
}
