import { useState, type FormEvent } from 'react'
import { useMutation, useQueries, useQuery, useQueryClient } from '@tanstack/react-query'
import { attachTask, canDetachTask, changeSprintState, deleteSprint, detachTask, getProjectSprints, getSprintHistory,
  getSprintWorkload, saveSprint, type ProjectSprint, type SprintForm } from '../api/sprints.ts'
import { getTaskById, getTaskPage } from '../api/tasks.ts'
import type { ProjectDetail } from '../types/project.ts'

const statusLabels: Record<ProjectSprint['status'], string> = { Planned: 'Dự kiến', Active: 'Đang chạy', Completed: 'Hoàn tất' }
const scopeLabels = { TaskAdded: 'Thêm task', TaskRemoved: 'Gỡ task', TaskDeleted: 'Xóa task' }

function SprintMetrics({ sprintId, members }: { sprintId: string; members: ProjectDetail['members'] }) {
  const [asOf, setAsOf] = useState('')
  const zone = Intl.DateTimeFormat().resolvedOptions().timeZone || 'Asia/Ho_Chi_Minh'
  const workload = useQuery({ queryKey: ['sprint-workload', sprintId], queryFn: () => getSprintWorkload(sprintId), retry: false })
  const history = useQuery({ queryKey: ['sprint-history', sprintId, zone, asOf],
    queryFn: () => getSprintHistory(sprintId, zone, asOf || undefined), retry: false })
  const total = Math.max(1, ...(history.data?.points.map(point => point.total) ?? []))
  return (
    <div>
      <h3>Khối lượng công việc theo thành viên</h3>
      {workload.isLoading && <p role="status">Đang tải khối lượng công việc…</p>}
      {workload.isError && <p role="alert">{workload.error.message} <button type="button" onClick={() => void workload.refetch()}>Thử lại</button></p>}
      {workload.data?.assignees.length === 0 && <p>Sprint chưa có công việc.</p>}
      <ul>{workload.data?.assignees.map(row => <li key={row.assigneeId ?? 'unassigned'}>
        {members.find(member => member.userId === row.assigneeId)?.displayName || row.assigneeId || 'Chưa giao'} · {row.remainingTasks}/{row.tasks} việc còn lại · {row.remainingHours === null ? 'Chưa rõ số giờ' : `${row.remainingHours.toLocaleString('vi-VN')} giờ`}
        {row.workItemsWithUnknownHours > 0 && ` · ${row.workItemsWithUnknownHours} việc thiếu ước lượng`}
      </li>)}</ul>

      <h3>Burndown · Công việc còn lại theo ngày</h3>
      <label className="form-group">Xem đến thời điểm ({zone})
        <input className="form-input" type="datetime-local" max={localDateTime()} onChange={event => {
          setAsOf(event.target.value ? new Date(event.target.value).toISOString() : '')
        }} />
      </label>
      {history.isLoading && <p role="status">Đang tải lịch sử…</p>}
      {history.isError && <p role="alert">{history.error.message} <button type="button" onClick={() => void history.refetch()}>Thử lại</button></p>}
      {history.data?.points.length === 0 && <p>Chưa có dữ liệu burndown ở thời điểm đã chọn.</p>}
      <ol>{history.data?.points.map(point => <li key={point.date}>
        {point.date} · <meter min={0} max={total} value={point.remaining} aria-label={`Công việc còn lại ngày ${point.date}`} /> {point.remaining}/{point.total} việc
      </li>)}</ol>
      {history.data && history.data.scopeChanges.length > 0 && <details>
        <summary>Thay đổi phạm vi</summary>
        <ul>{history.data.scopeChanges.map((event, index) => <li key={`${event.taskId}-${index}`}>
          {new Date(event.observedAtUtc).toLocaleString('vi-VN')} · {scopeLabels[event.reason]} · {event.taskId}
        </li>)}</ul>
      </details>}
    </div>
  )
}

function localDateTime() {
  const now = new Date()
  return new Date(now.getTime() - now.getTimezoneOffset() * 60000).toISOString().slice(0, 16)
}

function SprintTasks({ sprint, allowDetach, busy, onDetach }: {
  sprint: ProjectSprint; allowDetach: boolean; busy: boolean; onDetach: (taskId: string) => void
}) {
  const [page, setPage] = useState(1)
  const pageSize = 10
  const last = Math.max(1, Math.ceil(sprint.tasks.length / pageSize))
  const current = Math.min(page, last)
  const visible = sprint.tasks.slice((current - 1) * pageSize, current * pageSize)
  const details = useQueries({ queries: visible.map(task => ({
    queryKey: ['sprint-task-detail', task.taskId], queryFn: () => getTaskById(task.taskId), retry: false,
  })) })
  if (visible.length === 0) return null
  return (
    <>
      <h4>Công việc trong sprint</h4>
      <ul>{visible.map((task, index) => {
        const detail = details[index]
        const name = detail.data?.title ?? task.taskId
        return <li key={task.taskId}>
          <span>{name}</span>
          {allowDetach && <button type="button" aria-label={`Gỡ ${name} khỏi sprint`} disabled={busy || detail.isError}
            onClick={() => onDetach(task.taskId)}>Gỡ</button>}
        </li>
      })}</ul>
      {last > 1 && <nav className="dashboard-pagination" aria-label="Phân trang công việc trong sprint">
        <button type="button" disabled={current === 1} onClick={() => setPage(current - 1)}>Trang trước</button>
        <span>Trang {current}/{last}</span>
        <button type="button" disabled={current === last} onClick={() => setPage(current + 1)}>Trang sau</button>
      </nav>}
    </>
  )
}

function TaskPicker({ projectId, excluded, disabled, onAttach }: {
  projectId: string
  excluded: Set<string>
  disabled: boolean
  onAttach: (id: string) => void
}) {
  const [search, setSearch] = useState('')
  const [page, setPage] = useState(1)
  const [selected, setSelected] = useState('')
  const tasks = useQuery({
    queryKey: ['tasks', projectId, 'sprint-picker', search, page],
    queryFn: () => getTaskPage(projectId, page, 20, { search }), retry: false,
  })
  const available = tasks.data?.items.filter(task => !excluded.has(task.id)) ?? []
  const canAttach = available.some(task => task.id === selected) && !tasks.isError
  return (
    <form onSubmit={event => { event.preventDefault(); if (canAttach) { onAttach(selected); setSelected('') } }}>
      <label className="form-group">Tìm công việc để thêm
        <input className="form-input" value={search} onChange={event => { setSearch(event.target.value); setPage(1); setSelected('') }} />
      </label>
      {tasks.isLoading && <p role="status">Đang tải công việc…</p>}
      {tasks.isError && <p role="alert">{tasks.error.message} <button type="button" onClick={() => void tasks.refetch()}>Thử lại</button></p>}
      <label className="form-group">Công việc
        <select className="form-select" value={canAttach ? selected : ''} onChange={event => setSelected(event.target.value)}>
          <option value="">Chọn công việc</option>
          {available.map(task => <option key={task.id} value={task.id}>{task.title}</option>)}
        </select>
      </label>
      <div className="dashboard-actions">
        <button type="button" className="btn btn-secondary" disabled={page === 1} onClick={() => { setPage(page - 1); setSelected('') }}>Trang trước</button>
        <button type="button" className="btn btn-secondary" disabled={page * 20 >= (tasks.data?.totalCount ?? 0)} onClick={() => { setPage(page + 1); setSelected('') }}>Trang sau</button>
        <button type="submit" className="btn btn-primary" disabled={disabled || !canAttach}>Thêm vào sprint</button>
      </div>
    </form>
  )
}

export function SprintWorkspace({ project }: { project: ProjectDetail }) {
  const client = useQueryClient()
  const [open, setOpen] = useState(false)
  const [selected, setSelected] = useState<string>()
  const [editing, setEditing] = useState<ProjectSprint | 'new'>()
  const manager = !project.archivedAt && (project.myRole === 'Owner' || project.myRole === 'Admin')
  const list = useQuery({ queryKey: ['sprints', project.id], queryFn: () => getProjectSprints(project.id), enabled: open, retry: false })
  const change = useMutation({
    mutationFn: (execute: () => Promise<unknown>) => execute(),
    onSuccess: () => Promise.all([
      client.invalidateQueries({ queryKey: ['sprints', project.id] }),
      client.invalidateQueries({ queryKey: ['dashboard', project.id] }),
      client.invalidateQueries({ queryKey: ['sprint-workload'] }),
      client.invalidateQueries({ queryKey: ['sprint-history'] }),
    ]),
  })
  const selectedSprint = list.data?.find(sprint => sprint.id === selected)
  const edit = editing && editing !== 'new' ? editing : undefined
  function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    const data: SprintForm = {
      name: String(fields.get('name')).trim(), goal: String(fields.get('goal')).trim() || null,
      startDate: String(fields.get('startDate')) || null, endDate: String(fields.get('endDate')) || null,
    }
    change.mutate(() => saveSprint(project.id, data, edit?.id), { onSuccess: () => setEditing(undefined) })
  }
  return (
    <section className="dashboard-panel">
      <button type="button" className="action-button-neutral" aria-expanded={open} onClick={() => setOpen(!open)}>Quản lý sprint</button>
      {open && <>
        <h2>Sprint của dự án</h2>
        {change.isError && <p role="alert">{change.error.message}</p>}
        {list.isLoading && <p role="status">Đang tải sprint…</p>}
        {list.isError && <p role="alert">{list.error.message} <button type="button" onClick={() => void list.refetch()}>Thử lại</button></p>}
        {list.data?.length === 0 && <p>Chưa có sprint.</p>}
        <ul className="dashboard-project-list">
          {list.data?.map(sprint => <li key={sprint.id}>
            <button type="button" className="btn btn-secondary" aria-pressed={selected === sprint.id}
              onClick={() => setSelected(sprint.id)}>{sprint.name} · {statusLabels[sprint.status]}</button>
          </li>)}
        </ul>
        {manager && <button type="button" className="btn btn-primary" disabled={change.isPending} onClick={() => setEditing('new')}>Tạo sprint</button>}
        {manager && editing && <form key={edit?.id ?? 'new'} onSubmit={save}>
          <fieldset disabled={change.isPending}>
            <legend>{edit ? 'Sửa sprint' : 'Tạo sprint'}</legend>
            <label className="form-group">Tên sprint<input name="name" className="form-input" required maxLength={200} defaultValue={edit?.name} /></label>
            <label className="form-group">Mục tiêu<textarea name="goal" className="form-input" defaultValue={edit?.goal ?? ''} /></label>
            <label className="form-group">Ngày bắt đầu<input name="startDate" className="form-input" type="date" defaultValue={edit?.startDate?.slice(0, 10)} /></label>
            <label className="form-group">Ngày kết thúc<input name="endDate" className="form-input" type="date" defaultValue={edit?.endDate?.slice(0, 10)} /></label>
            <button className="btn btn-primary" type="submit">Lưu sprint</button>
            <button className="btn btn-secondary" type="button" onClick={() => setEditing(undefined)}>Hủy</button>
          </fieldset>
        </form>}
        {selectedSprint && <article>
          <h3>{selectedSprint.name}</h3>
          {selectedSprint.goal && <p>{selectedSprint.goal}</p>}
          {manager && selectedSprint.status === 'Planned' && <div className="dashboard-actions">
            <button type="button" disabled={change.isPending} onClick={() => setEditing(selectedSprint)}>Sửa sprint</button>
            <button type="button" disabled={change.isPending} onClick={() => change.mutate(() => changeSprintState(selectedSprint.id, 'start'))}>Bắt đầu sprint</button>
            <button type="button" disabled={change.isPending} onClick={() => {
              if (window.confirm(`Xóa sprint “${selectedSprint.name}”?`)) {
                change.mutate(() => deleteSprint(selectedSprint.id), { onSuccess: () => { setSelected(undefined); setEditing(undefined) } })
              }
            }}>Xóa sprint</button>
          </div>}
          {manager && selectedSprint.status === 'Active' && <button type="button" disabled={change.isPending} onClick={() => {
            if (window.confirm('Hoàn thành sprint này?')) change.mutate(() => changeSprintState(selectedSprint.id, 'complete'))
          }}>Hoàn thành sprint</button>}
          {manager && selectedSprint.status !== 'Completed' && <TaskPicker key={selectedSprint.id} projectId={project.id}
            excluded={new Set(selectedSprint.tasks.map(task => task.taskId))} disabled={change.isPending}
            onAttach={taskId => change.mutate(() => attachTask(selectedSprint.id, taskId))} />}
          <SprintTasks key={selectedSprint.id} sprint={selectedSprint}
            allowDetach={manager && selectedSprint.status !== 'Completed' && canDetachTask} busy={change.isPending}
            onDetach={taskId => change.mutate(() => detachTask(selectedSprint.id, taskId))} />
          <details key={selectedSprint.id} open>
            <summary>Khối lượng công việc và burndown</summary>
            <SprintMetrics sprintId={selectedSprint.id} members={project.members} />
          </details>
        </article>}
      </>}
    </section>
  )
}
