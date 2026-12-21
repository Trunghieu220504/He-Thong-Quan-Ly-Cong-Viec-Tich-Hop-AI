import { useEffect, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { TaskCollaboration } from './TaskCollaboration'
import { ApiError } from '../api/client.ts'
import { getTaskRisk } from '../api/risk.ts'
import { canDetachTask, detachTask, getProjectSprints } from '../api/sprints.ts'
import { deleteTask, updateTask } from '../api/tasks.ts'
import type { ProjectMember } from '../types/project.ts'
import type { TaskItem, TaskPriority, TaskStatus } from '../types/task.ts'
import {
  BookmarkIcon,
  CloseIcon,
  PriorityDownIcon,
  PriorityEqualIcon,
  PriorityUpIcon,
  RobotIcon,
} from './AppIcons.tsx'

import { readTaskPlanning, TaskPlanningFields } from './TaskPlanningFields.tsx'
import type { TaskPlanning } from '../types/task.ts'

interface Props {
  isOpen: boolean
  task: TaskItem | null
  members: ProjectMember[]
  isViewer?: boolean
  canManage: boolean
  onClose: () => void
}

export function TaskDetailModal({ isOpen, task, members, isViewer = false, canManage, onClose }: Props) {
  const queryClient = useQueryClient()

  const [title, setTitle] = useState('')
  const [description, setDescription] = useState('')
  const [status, setStatus] = useState<TaskStatus>('Todo')
  const [priority, setPriority] = useState<TaskPriority>('Medium')
  const [assigneeId, setAssigneeId] = useState<string>('')
  const [dueDate, setDueDate] = useState<string>('')
  const [errorMsg, setErrorMsg] = useState<string | null>(null)
  const [successMsg, setSuccessMsg] = useState<string | null>(null)

  // Điền dữ liệu khi mở modal hoặc đổi task
  useEffect(() => {
    if (task) {
      setTitle(task.title || '')
      setDescription(task.description || '')
      setStatus(task.status || 'Todo')
      setPriority(task.priority || 'Medium')
      setAssigneeId(task.assigneeId || '')
      setDueDate(task.dueDate ? task.dueDate.slice(0, 10) : '')
      setErrorMsg(null)
      setSuccessMsg(null)
    }
  }, [task])

  // Lấy đánh giá rủi ro từ Risk AI
  const { data: riskData, isLoading: isRiskLoading, isError: isRiskError, refetch: reloadRisk } = useQuery({
    queryKey: ['task-risk', task?.id],
    queryFn: () => (task?.id ? getTaskRisk(task.id) : null),
    enabled: isOpen && !!task?.id,
    retry: false,
    staleTime: 60 * 1000,
  })

  const sprints = useQuery({
    queryKey: ['sprints', task?.projectId],
    queryFn: () => getProjectSprints(task!.projectId),
    enabled: isOpen && !!task && canManage,
  })
  const updateMutation = useMutation({
    mutationFn: async (planning: TaskPlanning) => {
      if (!task) return
      await updateTask(task.id, {
        ...planning,
        version: task.version,
        title: title.trim(),
        description: description.trim() || undefined,
        status,
        priority,
        assigneeId: assigneeId || undefined,
        dueDate: dueDate || undefined,
      })
    },
    onSuccess: () => {
      setSuccessMsg('Đã lưu thay đổi thành công!')
      setTimeout(() => {
        onClose()
      }, 600)
    },
    onError: (err) => {
      setErrorMsg(err instanceof ApiError && err.status === 409
        ? 'Công việc đã được cập nhật. Hãy đóng rồi mở lại để xem phiên bản mới trước khi sửa tiếp.'
        : err.message)
    },
    onSettled: () => {
      // PUT may have saved even when a subsequent status/assignee PATCH failed.
      queryClient.invalidateQueries({ queryKey: ['tasks', task?.projectId] })
      queryClient.invalidateQueries({ queryKey: ['task-risk', task?.id] })
      queryClient.invalidateQueries({ queryKey: ['dashboard', task?.projectId] })
    },
  })

  const deletion = useMutation({
    mutationFn: (item: TaskItem) => deleteTask(item.id),
    onSuccess: (_, item) => {
      queryClient.setQueryData<TaskItem[]>(['tasks', item.projectId], (items) => items?.filter((t) => t.id !== item.id))
      void queryClient.invalidateQueries({ queryKey: ['tasks', item.projectId] })
      void queryClient.invalidateQueries({ queryKey: ['dashboard', item.projectId] })
      onClose()
    },
    onError: (err) => setErrorMsg(err.message),
  })
  const removal = useMutation({
    mutationFn: ({ sprintId, taskId }: { sprintId: string; taskId: string }) => detachTask(sprintId, taskId),
    onSuccess: async () => {
      setSuccessMsg('Đã gỡ công việc khỏi Sprint. Công việc vẫn còn trên bảng.')
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['sprints', task?.projectId] }),
        queryClient.invalidateQueries({ queryKey: ['dashboard', task?.projectId] }),
      ])
    },
    onError: (err) => setErrorMsg(err.message),
  })
  const busy = deletion.isPending || removal.isPending || updateMutation.isPending || updateMutation.isSuccess
  const hasConflict = updateMutation.error instanceof ApiError && updateMutation.error.status === 409
  if (!isOpen || !task) return null
  const memberships = sprints.data?.filter((sprint) => sprint.tasks.some((item) => item.taskId === task.id)) ?? []


  const handleSave = (e: React.FormEvent<HTMLFormElement>) => {
    e.preventDefault()
    if (busy || isViewer || hasConflict) return
    if (!title.trim()) {
      setErrorMsg('Vui lòng nhập tiêu đề công việc')
      return
    }
    setErrorMsg(null)
    updateMutation.mutate(readTaskPlanning(e.currentTarget))
  }

  const renderRiskSection = () => {
    if (isRiskLoading) {
      return (
        <div className="risk-evaluation-box loading">
          <RobotIcon className="robot-icon spin" />
          <span>Đang phân tích rủi ro bằng AI...</span>
        </div>
      )
    }

    if (isRiskError) {
      return (
        <div className="risk-evaluation-box none" role="alert">
          <p>Không thể tải dự đoán rủi ro cho công việc này.</p>
          <button type="button" className="btn btn-secondary" onClick={() => void reloadRisk()}>Thử lại dự đoán</button>
        </div>
      )
    }

    if (!riskData || !riskData.risk) {
      return (
        <div className="risk-evaluation-box none">
          <RobotIcon className="robot-icon" />
          <div>
            <strong>AI: Chưa có dự đoán</strong>
            <p className="risk-desc">Mô hình AI chưa có dữ liệu hoặc dịch vụ dự đoán đang bận.</p>
          </div>
        </div>
      )
    }

    const { risk, source, dataSource, modelVersion, predictedAtUtc, topFactors } = riskData
    const labels = { low: 'Rủi ro thấp', medium: 'Rủi ro trung bình', high: 'Rủi ro cao' }
    const colors = { low: 'text-green', medium: 'text-yellow', high: 'text-red' }
    const factorLabels: Record<string, string> = {
      estimated_hours: 'Giờ ước tính',
      days_until_due: 'Số ngày còn lại',
      progress_percent: 'Tiến độ',
    }
    const timestamp = predictedAtUtc ? new Date(predictedAtUtc) : null
    return (
      <div className={`risk-evaluation-box ${risk}`}>
        <div className="risk-box-header">
          <RobotIcon className={`robot-icon ${colors[risk]}`} />
          <span className={`risk-badge badge-${risk}`}>{labels[risk]}</span>
        </div>
        <p className="risk-desc">
          Nguồn: {source}
          {!topFactors?.length && ' · Chưa có giải thích'}
          {!modelVersion && ' · Chưa có phiên bản mô hình'}
          {(!timestamp || Number.isNaN(timestamp.getTime())) && ' · Chưa có thời điểm đánh giá'}
          {dataSource === 'simulated' ? ' · Dữ liệu mô phỏng (dự phòng)' : dataSource && ` · ${dataSource}`}
          {modelVersion && ` · Mô hình ${modelVersion}`}
          {timestamp && !Number.isNaN(timestamp.getTime()) && ` · ${timestamp.toLocaleString('vi-VN')}`}
        </p>
        {!!topFactors?.length && (
          <p className="risk-desc">
            Yếu tố ảnh hưởng: {topFactors.map(({ feature, impact }) =>
              `${factorLabels[feature] ?? feature} (${impact > 0 ? 'tăng' : 'giảm'} rủi ro)`,
            ).join(', ')}
          </p>
        )}
      </div>
    )
  }

  return (
    <div className="modal-backdrop" onClick={busy ? undefined : onClose}>
      <div
        className="modal-container task-detail-modal"
        onClick={(e) => e.stopPropagation()}
        role="dialog"
        aria-modal="true"
      >
        {/* Modal Header */}
        <div className="modal-header">
          <div className="task-detail-header-left">
            <span className="task-key-badge">
              <BookmarkIcon />
              {task.id}
            </span>
            <span className="task-detail-header-label">Chi tiết & Sửa công việc</span>
          </div>
          <button
            type="button"
            className="modal-close-btn"
            onClick={onClose}
            aria-label="Đóng"
            disabled={busy}
          >
            <CloseIcon />
          </button>
        </div>

        {/* Modal Body / Form */}
        <form onSubmit={handleSave}>
          <div className="modal-body task-detail-body">
            {errorMsg && <div role="alert" className="pmai-alert pmai-alert-error">{errorMsg}</div>}
            {successMsg && <div className="pmai-alert pmai-alert-success">{successMsg}</div>}
            {isViewer && (
              <div className="pmai-alert pmai-alert-info">
                Bạn đang xem với vai trò Viewer (chỉ đọc). Không thể lưu thay đổi.
              </div>
            )}

            {/* Tiêu đề */}
            <div className="form-group">
              <label htmlFor="task-detail-title">Tiêu đề công việc <span className="required">*</span></label>
              <input
                id="task-detail-title"
                type="text"
                className="pmai-input"
                value={title}
                onChange={(e) => setTitle(e.target.value)}
                disabled={isViewer || busy}
                required
              />
            </div>

            {/* Mô tả */}
            <div className="form-group">
              <label htmlFor="task-detail-desc">Mô tả công việc</label>
              <textarea
                id="task-detail-desc"
                className="pmai-textarea"
                rows={4}
                value={description}
                onChange={(e) => setDescription(e.target.value)}
                disabled={isViewer || busy}
                placeholder="Nhập chi tiết các yêu cầu, checklist hoặc tài liệu đính kèm..."
              />
            </div>

            {/* Grid 2 cột cho Status & Priority */}
            <div className="form-grid-row">
              <div className="form-group">
                <label htmlFor="task-detail-status">Trạng thái</label>
                <select
                  id="task-detail-status"
                  className="pmai-select"
                  value={status}
                  onChange={(e) => setStatus(e.target.value as TaskStatus)}
                  disabled={isViewer || busy}
                >
                  <option value="Todo">To Do (Chưa thực hiện)</option>
                  <option value="InProgress">In Progress (Đang thực hiện)</option>
                  <option value="Done">Done (Hoàn thành)</option>
                </select>
              </div>

              <div className="form-group">
                <label htmlFor="task-detail-priority">Mức ưu tiên</label>
                <div className="priority-select-wrap">
                  <select
                    id="task-detail-priority"
                    className="pmai-select"
                    value={priority}
                    onChange={(e) => setPriority(e.target.value as TaskPriority)}
                    disabled={isViewer || busy}
                  >
                    <option value="Low">Thấp (Low)</option>
                    <option value="Medium">Trung bình (Medium)</option>
                    <option value="High">Khẩn cấp (High)</option>
                  </select>
                  <div className="priority-icon-indicator">
                    {priority === 'High' && <PriorityUpIcon />}
                    {priority === 'Medium' && <PriorityEqualIcon />}
                    {priority === 'Low' && <PriorityDownIcon />}
                  </div>
                </div>
              </div>
            </div>

            {/* Grid 2 cột cho Assignee & Due Date */}
            <div className="form-grid-row">
              <div className="form-group">
                <label htmlFor="task-detail-assignee">Người phụ trách</label>
                <select
                  id="task-detail-assignee"
                  className="pmai-select"
                  value={assigneeId}
                  onChange={(e) => setAssigneeId(e.target.value)}
                  disabled={isViewer || busy}
                >
                  <option value="">(Chưa phân công)</option>
                  {members.map((m) => (
                    <option key={m.userId} value={m.userId}>
                      {m.displayName || m.userId} ({m.role})
                    </option>
                  ))}
                </select>
              </div>

              <div className="form-group">
                <label htmlFor="task-detail-due">Hạn hoàn thành (Due Date)</label>
                <input
                  id="task-detail-due"
                  type="date"
                  className="pmai-input"
                  value={dueDate}
                  onChange={(e) => setDueDate(e.target.value)}
                  disabled={isViewer || busy}
                />
              </div>
            </div>

            <TaskPlanningFields task={task} disabled={isViewer || busy} done={status === 'Done' || task.status === 'Done'} />

            {/* Phần đánh giá Rủi ro AI (PMS-158) */}
            {canManage && (
              <section aria-label="Sprint của công việc">
                <h3>Sprint của công việc</h3>
                {sprints.isError ? <p role="alert">Không tải được danh sách Sprint. <button type="button" onClick={() => void sprints.refetch()}>Thử lại</button></p>
                  : sprints.isPending ? <p>Đang tải Sprint…</p>
                  : memberships.length ? <ul>{memberships.map((sprint) => (
                    <li key={sprint.id}>
                      {sprint.name}{' '}
                      {sprint.status === 'Completed' ? '(đã hoàn tất)' : (
                        <button type="button" disabled={busy || !canDetachTask}
                          onClick={() => {
                            if (window.confirm(`Gỡ “${task.title}” khỏi Sprint “${sprint.name}”? Công việc vẫn còn trong dự án.`)) {
                              setErrorMsg(null)
                              setSuccessMsg(null)
                              removal.mutate({ sprintId: sprint.id, taskId: task.id })
                            }
                          }}>Gỡ khỏi Sprint</button>
                      )}
                    </li>
                  ))}</ul> : <p>Công việc chưa thuộc Sprint nào.</p>}
                {!canDetachTask && memberships.some((sprint) => sprint.status !== 'Completed') && <p>API gỡ công việc khỏi Sprint chưa sẵn sàng.</p>}
              </section>
            )}
            <div className="form-group">
              <label>Đánh giá rủi ro từ mô hình AI</label>
              {renderRiskSection()}
              <TaskCollaboration id={task.id} readOnly={isViewer} manager={canManage} />
            </div>
          </div>

          {/* Modal Footer */}
          <div className="modal-footer">
            {canManage && (
              <button type="button" className="pmai-btn pmai-btn-subtle" disabled={busy}
                onClick={() => {
                  if (window.confirm(`Xóa công việc “${task.title}” khỏi dự án?`)) {
                    setErrorMsg(null)
                    deletion.mutate(task)
                  }
                }}>
                {deletion.isPending ? 'Đang xóa…' : 'Xóa công việc'}
              </button>
            )}
            <button
              type="button"
              className="pmai-btn pmai-btn-subtle"
              onClick={onClose}
              disabled={busy}
            >
              Hủy
            </button>
            {!isViewer && (
              <button
                type="submit"
                className="pmai-btn pmai-btn-primary"
                disabled={busy || hasConflict}
              >
                {updateMutation.isPending ? 'Đang lưu...' : 'Lưu thay đổi'}
              </button>
            )}
          </div>
        </form>
      </div>
    </div>
  )
}
