import { apiClient, IS_MOCK } from './client.ts'

export interface ProjectSprint {
  id: string
  name: string
  status: 'Planned' | 'Active' | 'Completed'
  tasks: { taskId: string }[]
}

export async function getProjectSprints(projectId: string): Promise<ProjectSprint[]> {
  if (IS_MOCK) return []
  return apiClient<ProjectSprint[]>(`/api/projects/${projectId}/sprints`)
}

// The backend team supplies the DELETE route template when the endpoint ships.
const detachRoute: string = import.meta.env.VITE_SPRINT_DETACH_PATH || ''
export const canDetachTask = !IS_MOCK && detachRoute.startsWith('/api/sprints/')
  && detachRoute.includes('{sprintId}') && detachRoute.includes('{taskId}')

export async function detachTask(sprintId: string, taskId: string): Promise<void> {
  if (!canDetachTask) throw new Error('API gỡ công việc khỏi Sprint chưa sẵn sàng.')
  const path = detachRoute.replace('{sprintId}', encodeURIComponent(sprintId)).replace('{taskId}', encodeURIComponent(taskId))
  await apiClient<void>(path, { method: 'DELETE' })
}
