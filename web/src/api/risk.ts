import { apiClient, IS_MOCK } from './client.ts'
import { mockService } from './mockData.ts'
import type { TaskRiskResponse } from '../types/task.ts'

export async function getTaskRisk(taskId: string): Promise<TaskRiskResponse | null> {
  if (IS_MOCK) {
    return mockService.getTaskRisk(taskId)
  }

  return apiClient<TaskRiskResponse>(`/api/tasks/${taskId}/risk`)
}
