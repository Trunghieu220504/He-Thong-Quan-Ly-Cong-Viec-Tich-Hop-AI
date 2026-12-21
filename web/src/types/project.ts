export type ProjectRole = 'Owner' | 'Admin' | 'Member' | 'Viewer'

export interface ProjectSummary {
  id: string
  name: string
  description?: string
  ownerId: string
  myRole: ProjectRole
  memberCount: number
  createdAt: string
  archivedAt?: string | null
}

export interface ProjectMember {
  userId: string
  role: ProjectRole
  joinedAt: string
  displayName?: string
}

export interface ProjectDetail {
  id: string
  archivedAt?: string | null
  name: string
  description?: string
  ownerId: string
  myRole: ProjectRole
  createdAt: string
  updatedAt?: string
  startDate?: string | null
  endDate?: string | null
  members: ProjectMember[]
}

export interface CreateProjectRequest {
  name: string
  description?: string
  startDate?: string | null
  endDate?: string | null
}

export type AddMemberRequest = { role: ProjectRole } & ({ userId: string; email?: never } | { email: string; userId?: never })

export type MilestoneStatus = 'Planned' | 'InProgress' | 'Completed'

export interface ProjectMilestone {
  id: string
  name: string
  dueDate: string
  status: MilestoneStatus
  taskIds: string[]
}

export interface ProjectsListResponse {
  items: ProjectSummary[]
  page: number
  pageSize: number
  totalCount: number
}
