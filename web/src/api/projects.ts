import { apiClient, IS_MOCK } from './client.ts'
import { mockService } from './mockData.ts'
import type { AddMemberRequest, CreateProjectRequest, ProjectDetail, ProjectsListResponse } from '../types/project.ts'

export async function getProjects(page = 1, pageSize = 20, search = ''): Promise<ProjectsListResponse> {
  if (IS_MOCK) {
    const response = mockService.getProjects()
    const matches = response.items.filter(project => project.name.toLowerCase().includes(search.toLowerCase()))
    return { items: matches.slice((page - 1) * pageSize, page * pageSize), totalCount: matches.length, page, pageSize }
  }

  return apiClient<ProjectsListResponse>(`/api/projects?page=${page}&pageSize=${pageSize}${search ? `&search=${encodeURIComponent(search)}` : ''}`)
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
    mockService.addProjectMember(projectId, data)
    return
  }

  await apiClient<void>(`/api/projects/${projectId}/members`, {
    method: 'POST',
    body: JSON.stringify({ userId: data.userId, role: data.role }),
  })
}

