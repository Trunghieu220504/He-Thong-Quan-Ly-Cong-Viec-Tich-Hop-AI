import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useNavigate } from 'react-router-dom'
import { apiClient, IS_MOCK } from '../api/client'
import { getProject } from '../api/projects'
import type { ProjectMember, ProjectRole, ProjectDetail } from '../types/project'

interface Milestone { id: string; name: string; dueDate: string; status: string; taskIds: string[] }
type ProjectDates = ProjectDetail & { startDate?: string; endDate?: string }

export function ProjectSettings({ projectId, role, members }: { projectId: string; role: ProjectRole; members: ProjectMember[] }) {
  const client = useQueryClient()
  const navigate = useNavigate()
  const base = '/api/projects/' + projectId
  const manager = role === 'Owner' || role === 'Admin'
  const project = useQuery<ProjectDates>({ queryKey: ['project', projectId], queryFn: () => getProject(projectId) })
  const milestones = useQuery({ queryKey: ['milestones', projectId], queryFn: () => apiClient<Milestone[]>(base + '/milestones'), enabled: !IS_MOCK })
  const [editing, setEditing] = useState<Milestone | null>(null)
  const change = useMutation({
    mutationFn: ({ path, method, body }: { path: string; method: string; body?: unknown }) =>
      apiClient(base + path, { method, body: body === undefined ? undefined : JSON.stringify(body) }),
    onSuccess: (_, op) => {
      void client.invalidateQueries({ queryKey: ['projects'] })
      void client.invalidateQueries({ queryKey: ['project', projectId] })
      void client.invalidateQueries({ queryKey: ['milestones', projectId] })
      if (!op.path && op.method === 'DELETE') navigate('/projects')
      setEditing(null)
    },
  })
  if (IS_MOCK) return null
  return <section className="modal-body" aria-label="Quản lý dự án">
    {change.isError && <p role="alert">{change.error.message}</p>}
    {change.isSuccess && <p role="status">Đã cập nhật.</p>}
    <fieldset disabled={change.isPending} style={{minWidth:0}}>
      <legend>Cài đặt dự án</legend>
      {manager && project.data && <form key={project.data.updatedAt} onSubmit={e => {
        e.preventDefault()
        const fields = new FormData(e.currentTarget)
        change.mutate({path:'', method:'PUT',body:{name:fields.get('name'),description:fields.get('description'),
          startDate:fields.get('start') || null, endDate:fields.get('end') || null}})
      }}>
        <label className="form-group">Tên dự án<input className="form-input" name="name" required defaultValue={project.data.name}/></label>
        <label className="form-group">Mô tả<textarea className="form-input" name="description" defaultValue={project.data.description}/></label>
        <label>Ngày bắt đầu <input type="date" name="start" defaultValue={project.data.startDate?.slice(0,10)}/></label>
        <label>Ngày kết thúc <input type="date" name="end" defaultValue={project.data.endDate?.slice(0,10)}/></label>
        <button>Lưu dự án</button>
        {role === 'Owner' && <button type="button" onClick={() => {
          if (confirm('Xóa dự án này?')) change.mutate({path:'',method:'DELETE'})
        }}>Xóa dự án</button>}
      </form>}
      {manager && members.filter(m => m.role !== 'Owner' && (role === 'Owner' || m.role !== 'Admin')).map(m =>
        <div key={m.userId}><label>{m.displayName || m.userId} <select aria-label={'Vai trò của ' + (m.displayName || m.userId)} value={m.role}
          onChange={e => change.mutate({path:'/members/'+m.userId,method:'PATCH',body:{role:e.target.value}})}>
          {role === 'Owner' && <option>Admin</option>}<option>Member</option><option>Viewer</option>
        </select></label> <button onClick={() => {if(confirm('Gỡ thành viên khỏi dự án?')) change.mutate({path:'/members/'+m.userId,method:'DELETE'})}}>Gỡ</button></div>)}
      <h3>Mốc thời gian</h3>
      {milestones.isPending ? <p role="status">Đang tải mốc…</p> : milestones.isError ? <p role="alert">{milestones.error.message} <button onClick={() => milestones.refetch()}>Thử lại</button></p> :
        !milestones.data.length ? <p>Chưa có mốc thời gian.</p> : <ul>{milestones.data.map(m => <li key={m.id}>{m.name} · {m.dueDate.slice(0,10)} · {m.status} {manager && <button onClick={() => setEditing(m)}>Sửa mốc</button>}</li>)}</ul>}
      {manager && milestones.isSuccess && <form key={editing?.id ?? milestones.dataUpdatedAt} onSubmit={e => {
        e.preventDefault()
        const fields = new FormData(e.currentTarget)
        change.mutate({path:'/milestones'+(editing ? '/'+editing.id : ''),method:editing?'PUT':'POST',
          body:{name:fields.get('name'),dueDate:fields.get('due'),status:fields.get('status'),taskIds:editing?.taskIds ?? []}})
      }}>
        <label className="form-group">Tên mốc<input className="form-input" name="name" required defaultValue={editing?.name}/></label>
        <label className="form-group">Ngày đến hạn<input type="date" name="due" required defaultValue={editing?.dueDate.slice(0,10)}/></label>
        <label>Trạng thái <select name="status" defaultValue={editing?.status ?? 'Planned'}><option>Planned</option><option>InProgress</option><option>Completed</option></select></label>
        <button>{editing ? 'Lưu mốc' : 'Thêm mốc'}</button>{editing && <button type="button" onClick={() => setEditing(null)}>Hủy</button>}
      </form>}
    </fieldset>
  </section>
}
