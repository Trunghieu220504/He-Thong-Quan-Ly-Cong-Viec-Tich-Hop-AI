import { useQuery } from '@tanstack/react-query'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { ApiError } from '../api/client.ts'
import { getProject } from '../api/projects.ts'
import { getTaskById } from '../api/tasks.ts'
import { TaskDetailModal } from '../components/TaskDetailModal.tsx'
import { useAuthStore } from '../stores/authStore.ts'

export function NotificationTaskPage() {
  const { taskId = '' } = useParams()
  const navigate = useNavigate()
  const sessionVersion = useAuthStore(state => state.sessionVersion)
  const task = useQuery({
    queryKey: ['notification-task', sessionVersion, taskId],
    queryFn: () => getTaskById(taskId),
    retry: false,
  })
  const projectId = task.isError ? undefined : task.data?.projectId
  const project = useQuery({
    queryKey: ['notification-project', sessionVersion, projectId],
    queryFn: () => getProject(projectId!),
    enabled: !!projectId,
    retry: false,
  })
  const failure = task.error || project.error
  const notAccessible = failure instanceof ApiError && [403, 404].includes(failure.status)
  if (failure) {
    return (
      <div className="status-state-box" role="alert">
        <h1>{notAccessible ? 'Công việc đã bị xóa hoặc bạn không còn quyền xem.' : 'Không thể tải công việc.'}</h1>
        {!notAccessible && <button type="button" className="btn btn-secondary" onClick={() => {
          if (task.isError) void task.refetch()
          else void project.refetch()
        }}>Thử lại</button>}
        <Link to="/projects">Về danh sách dự án</Link>
      </div>
    )
  }
  if (!task.data || !project.data) return <p role="status">Đang tải công việc…</p>

  const archived = !!project.data.archivedAt
  return (
    <TaskDetailModal key={taskId} isOpen task={task.data} members={project.data.members}
      isViewer={archived || project.data.myRole === 'Viewer'}
      canManage={!archived && (project.data.myRole === 'Owner' || project.data.myRole === 'Admin')}
      onClose={() => navigate(`/projects/${project.data.id}`, { replace: true })} />
  )
}
