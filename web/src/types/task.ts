export type TaskStatus = 'Todo' | 'InProgress' | 'Done'

export type TaskPriority = 'Low' | 'Medium' | 'High'

export type TaskRiskLevel = 'low' | 'medium' | 'high'

export interface TaskChecklistItem {
  title: string
  done: boolean
}

export interface TaskPlanning {
  estimatedHours?: number | null
  progressPercent?: number
  labels?: string[]
  subtasks?: TaskChecklistItem[]
}

export interface TaskItem extends TaskPlanning {
  id: string
  projectId: string
  title: string
  description?: string
  status: TaskStatus
  priority: TaskPriority
  assigneeId?: string
  assigneeName?: string
  dueDate?: string
  createdAt: string
  version?: number
  updatedAt?: string
}

export interface CreateTaskRequest extends TaskPlanning {
  title: string
  description?: string
  priority: TaskPriority
  assigneeId?: string
  dueDate?: string
}

export interface UpdateTaskStatusRequest {
  version?: number
  status: TaskStatus
}

export interface UpdateTaskAssigneeRequest {
  version?: number
  assigneeId?: string
}

export interface TaskRiskResponse {
  taskId: string
  risk: TaskRiskLevel
  source: string
  modelVersion?: string | null
  dataSource?: string | null
  predictedAtUtc?: string | null
  topFactors?: { feature: string; impact: number }[] | null
}
