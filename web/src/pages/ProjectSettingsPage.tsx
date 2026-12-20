import { useState, type FormEvent } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link, useParams } from 'react-router-dom'
import { IS_MOCK } from '../api/client.ts'
import { archiveProject, getProject, getProjectMilestones, removeProjectMilestone, saveProjectMilestone, updateProject } from '../api/projects.ts'
import { getTaskPage } from '../api/tasks.ts'
import type { MilestoneStatus, ProjectDetail, ProjectMilestone } from '../types/project.ts'

function ProjectDetails({ project }: { project: ProjectDetail }) {
  const client = useQueryClient()
  const canEdit = !IS_MOCK && !project.archivedAt && (project.myRole === 'Owner' || project.myRole === 'Admin')
  const refresh = () => Promise.all([
    client.invalidateQueries({ queryKey: ['project', project.id] }),
    client.invalidateQueries({ queryKey: ['projects'] }),
    client.invalidateQueries({ queryKey: ['dashboard', project.id] }),
  ])
  const update = useMutation({ mutationFn: (data: Parameters<typeof updateProject>[1]) => updateProject(project.id, data), onSuccess: refresh })
  const archive = useMutation({ mutationFn: () => archiveProject(project.id), onSuccess: refresh })
  const selectedError = update.error || archive.error
  function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    update.mutate({
      name: String(fields.get('name')).trim(),
      description: String(fields.get('description')).trim() || undefined,
      startDate: String(fields.get('startDate')) || null,
      endDate: String(fields.get('endDate')) || null,
    })
  }
  return (
    <section className="dashboard-panel">
      <h2>Chi tiết dự án</h2>
      {project.archivedAt && <p role="status">Dự án đã lưu trữ.</p>}
      {selectedError && <p role="alert">{selectedError.message}</p>}
      {update.isSuccess && !selectedError && <p role="status">Đã lưu thông tin dự án.</p>}
      <form key={project.updatedAt} onSubmit={save}>
        <fieldset disabled={!canEdit || update.isPending || archive.isPending}>
          <label className="form-group">Tên dự án<input name="name" className="form-input" required maxLength={200} defaultValue={project.name} /></label>
          <label className="form-group">Mô tả<textarea name="description" className="form-input" defaultValue={project.description} /></label>
          <label className="form-group">Ngày bắt đầu<input name="startDate" className="form-input" type="date" defaultValue={project.startDate?.slice(0, 10)} /></label>
          <label className="form-group">Ngày kết thúc<input name="endDate" className="form-input" type="date" defaultValue={project.endDate?.slice(0, 10)} /></label>
          {canEdit && <button type="submit" className="btn btn-primary">Lưu thông tin</button>}
        </fieldset>
      </form>
      {canEdit && project.myRole === 'Owner' && (
        <button type="button" className="btn btn-secondary" disabled={archive.isPending || update.isPending} onClick={() => {
          if (window.confirm('Lưu trữ dự án này?')) archive.mutate()
        }}>Lưu trữ dự án</button>
      )}
    </section>
  )
}

function MilestoneForm({ projectId, item, onClose }: { projectId: string; item?: ProjectMilestone; onClose: () => void }) {
  const client = useQueryClient()
  const [selected, setSelected] = useState(new Set(item?.taskIds ?? []))
  const [search, setSearch] = useState('')
  const [page, setPage] = useState(1)
  const tasks = useQuery({ queryKey: ['tasks', projectId, 'milestone', page, search],
    queryFn: () => getTaskPage(projectId, page, 15, { search }) })
  const save = useMutation({
    mutationFn: (data: Omit<ProjectMilestone, 'id'>) => saveProjectMilestone(projectId, data, item?.id),
    onSuccess: async () => { await client.invalidateQueries({ queryKey: ['milestones', projectId] }); onClose() },
  })
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    save.mutate({
      name: String(fields.get('name')).trim(),
      dueDate: String(fields.get('dueDate')),
      status: String(fields.get('status')) as MilestoneStatus,
      taskIds: Array.from(selected),
    })
  }
  return (
    <form onSubmit={submit}>
      {save.isError && <p role="alert">{save.error.message}</p>}
      <fieldset disabled={save.isPending}>
        <legend>{item ? 'Sửa mốc thời gian' : 'Thêm mốc thời gian'}</legend>
        <label className="form-group">Tên mốc<input name="name" className="form-input" required maxLength={200} defaultValue={item?.name} /></label>
        <label className="form-group">Hạn mốc<input name="dueDate" className="form-input" type="date" required defaultValue={item?.dueDate.slice(0, 10)} /></label>
        <label className="form-group">Trạng thái<select name="status" className="form-select" defaultValue={item?.status || 'Planned'}>
          <option value="Planned">Dự kiến</option><option value="InProgress">Đang thực hiện</option><option value="Completed">Hoàn tất</option>
        </select></label>
        <label className="form-group">Tìm công việc liên kết<input className="form-input" value={search} onChange={event => { setSearch(event.target.value); setPage(1) }} /></label>
        {tasks.isLoading && <p role="status">Đang tải công việc…</p>}
        {tasks.isError && <p role="alert">{tasks.error.message} <button type="button" onClick={() => void tasks.refetch()}>Thử lại</button></p>}
        {tasks.data?.items.map(task => <label className="form-group" key={task.id}>
          <input type="checkbox" checked={selected.has(task.id)} onChange={event => {
            const next = new Set(selected)
            if (event.target.checked) next.add(task.id)
            else next.delete(task.id)
            setSelected(next)
          }} /> {task.title}
        </label>)}
        <div className="dashboard-actions">
          <button type="button" className="btn btn-secondary" disabled={page === 1} onClick={() => setPage(page - 1)}>Trang việc trước</button>
          <button type="button" className="btn btn-secondary" disabled={page * 15 >= (tasks.data?.totalCount ?? 0)} onClick={() => setPage(page + 1)}>Trang việc sau</button>
          <span role="status">{selected.size} công việc đã chọn</span>
        </div>
        <button type="submit" className="btn btn-primary">Lưu mốc</button>
        <button type="button" className="btn btn-secondary" onClick={onClose}>Hủy</button>
      </fieldset>
    </form>
  )
}

function Milestones({ project }: { project: ProjectDetail }) {
  const client = useQueryClient()
  const [editing, setEditing] = useState<ProjectMilestone | 'new' | null>(null)
  const canEdit = !project.archivedAt && (project.myRole === 'Owner' || project.myRole === 'Admin')
  const milestones = useQuery({ queryKey: ['milestones', project.id], queryFn: () => getProjectMilestones(project.id) })
  const remove = useMutation({
    mutationFn: (id: string) => removeProjectMilestone(project.id, id),
    onSuccess: () => client.invalidateQueries({ queryKey: ['milestones', project.id] }),
  })
  return (
    <section className="dashboard-panel">
      <h2>Mốc thời gian</h2>
      {milestones.isLoading && <p role="status">Đang tải mốc thời gian…</p>}
      {milestones.isError && <p role="alert">{milestones.error.message} <button type="button" onClick={() => void milestones.refetch()}>Thử lại</button></p>}
      {remove.isError && <p role="alert">{remove.error.message}</p>}
      {milestones.data?.length === 0 && <p>Chưa có mốc thời gian.</p>}
      <ul className="dashboard-project-list">
        {milestones.data?.map(item => <li key={item.id}>
          <span>{item.name} · {item.dueDate.slice(0, 10)} · {item.status} · {item.taskIds.length} công việc</span>
          {canEdit && <div className="dashboard-actions">
            <button type="button" className="btn btn-secondary" onClick={() => setEditing(item)}>Sửa</button>
            <button type="button" className="btn btn-secondary" disabled={remove.isPending} onClick={() => {
              if (window.confirm(`Xóa mốc “${item.name}”?`)) { setEditing(null); remove.mutate(item.id) }
            }}>Xóa</button>
          </div>}
        </li>)}
      </ul>
      {canEdit && <button className="btn btn-secondary" type="button" onClick={() => setEditing('new')}>Thêm mốc</button>}
      {canEdit && editing && <MilestoneForm key={editing === 'new' ? 'new' : editing.id} projectId={project.id}
        item={editing === 'new' ? undefined : editing} onClose={() => setEditing(null)} />}
    </section>
  )
}

export function ProjectSettingsPage() {
  const { projectId = '' } = useParams()
  const project = useQuery({ queryKey: ['project', projectId], queryFn: () => getProject(projectId), retry: false })
  return (
    <div className="dashboard-page">
      <nav className="breadcrumbs-navigation"><Link to={`/projects/${projectId}`}>Bảng công việc</Link><span>/</span> Chi tiết dự án</nav>
      {project.isLoading && <p role="status">Đang tải dự án…</p>}
      {project.isError && <p role="alert">{project.error.message} <button type="button" onClick={() => void project.refetch()}>Thử lại</button></p>}
      {project.data && !project.isError && <>
        <ProjectDetails key={project.data.id} project={project.data} />
        {!IS_MOCK && <Milestones key={project.data.id} project={project.data} />}
      </>}
    </div>
  )
}
