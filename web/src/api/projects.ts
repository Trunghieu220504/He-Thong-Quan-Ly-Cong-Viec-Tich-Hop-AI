import { apiClient, IS_MOCK } from './client.ts'
import { mockService } from './mockData.ts'
import type { AddMemberRequest, CreateProjectRequest, ProjectDetail, ProjectMilestone, ProjectRole, ProjectsListResponse } from '../types/project.ts'

export async function getProjects(page = 1, pageSize = 20, search = ''): Promise<ProjectsListResponse> {
  const term = search.trim()
  if (IS_MOCK) {
    const items = mockService.getProjects().items
      .filter(project => project.name.toLowerCase().includes(term.toLowerCase()))
    return { items: items.slice((page - 1) * pageSize, page * pageSize), page, pageSize, totalCount: items.length }
  }

  const params = new URLSearchParams({ page: String(page), pageSize: String(pageSize) })
  if (term) params.set('search', term)
  return apiClient<ProjectsListResponse>(`/api/projects?${params}`)
}

export async function getProject(id: string): Promise<ProjectDetail> {
  if (IS_MOCK) {
    return mockService.getProject(id)
  }

  return apiClient<ProjectDetail>(`/api/projects/${id}`)
}

export async function createProject(data: CreateProjectRequest): Promise<{ id: string }> {
  if (IS_MOCK) {
    return mockService.createProject(data.name, data.description)
  }

  return apiClient<{ id: string }>('/api/projects', {
    method: 'POST',
    body: JSON.stringify(data),
  })
}

export async function addProjectMember(
  projectId: string,
  data: AddMemberRequest & { displayName?: string },
): Promise<void> {
  if (IS_MOCK) {
    mockService.addProjectMember(projectId, { ...data, userId: data.userId ?? data.email! })
    return
  }

  await apiClient<void>(`/api/projects/${projectId}/members`, {
    method: 'POST',
    body: JSON.stringify({ userId: data.userId, email: data.email, role: data.role }),
  })
}

export function updateProject(id: string, data: CreateProjectRequest) {
  return apiClient<void>(`/api/projects/${id}`, { method: 'PUT', body: JSON.stringify(data) })
}

export function archiveProject(id: string) {
  return apiClient<void>(`/api/projects/${id}`, { method: 'DELETE' })
}

export function updateProjectMemberRole(projectId: string, userId: string, role: ProjectRole) {
  return apiClient<void>(`/api/projects/${projectId}/members/${userId}`, {
    method: 'PATCH', body: JSON.stringify({ role }),
  })
}

export function removeProjectMember(projectId: string, userId: string) {
  return apiClient<void>(`/api/projects/${projectId}/members/${userId}`, { method: 'DELETE' })
}

export function getProjectMilestones(projectId: string) {
  return apiClient<ProjectMilestone[]>(`/api/projects/${projectId}/milestones`)
}

export function saveProjectMilestone(projectId: string, data: Omit<ProjectMilestone, 'id'>, milestoneId?: string) {
  const path = `/api/projects/${projectId}/milestones`
  return apiClient<ProjectMilestone>(milestoneId ? `${path}/${milestoneId}` : path, {
    method: milestoneId ? 'PUT' : 'POST', body: JSON.stringify(data),
  })
}

export function removeProjectMilestone(projectId: string, milestoneId: string) {
  return apiClient<void>(`/api/projects/${projectId}/milestones/${milestoneId}`, { method: 'DELETE' })
}

