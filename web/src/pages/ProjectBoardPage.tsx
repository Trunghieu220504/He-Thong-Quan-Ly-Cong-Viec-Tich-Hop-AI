import { useEffect, useMemo, useState } from 'react'
import { Link, useParams } from 'react-router-dom'
import {
  DndContext,
  DragOverlay,
  PointerSensor,
  useSensor,
  useSensors,
  type DragEndEvent,
  type DragStartEvent,
} from '@dnd-kit/core'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ApiError } from '../api/client.ts'
import { getProjectDashboard } from '../api/dashboard.ts'
import { getProject } from '../api/projects.ts'
import { getTaskPage, updateTaskStatus } from '../api/tasks.ts'
import { CreateTaskModal } from '../components/CreateTaskModal.tsx'
import { KanbanColumn } from '../components/KanbanColumn.tsx'
import { ProjectMembersModal } from '../components/ProjectMembersModal.tsx'
import { TaskCard } from '../components/TaskCard.tsx'
import { TaskDetailModal } from '../components/TaskDetailModal.tsx'
import type { TaskItem, TaskStatus } from '../types/task.ts'
import {
  FullscreenIcon,
  PlusIcon,
  SearchIcon,
  ShareIcon,
  SprintIcon,
  UsersGroupIcon,
} from '../components/AppIcons.tsx'
import { useAuthStore } from '../stores/authStore.ts'

const BOARD_COLUMNS: { id: TaskStatus; title: string }[] = [
  { id: 'Todo', title: 'To Do' },
  { id: 'InProgress', title: 'In Progress' },
  { id: 'Done', title: 'Done' },
]

function readCollapsedColumns(storageKey: string): TaskStatus[] {
  try {
    const saved = JSON.parse(localStorage.getItem(storageKey) || '[]')
    if (Array.isArray(saved)) {
      return BOARD_COLUMNS.filter(({ id }) => saved.some((col) => col?.id === id && col.isCollapsed === true)).map(({ id }) => id)
    }
  } catch {
    // Use the expanded board when browser storage is unavailable or invalid.
  }
  return []
}

export function ProjectBoardPage() {
  const { projectId } = useParams<{ projectId: string }>()
  return projectId ? <ProjectBoard key={projectId} projectId={projectId} /> : null
}

function ProjectBoard({ projectId }: { projectId: string }) {
  const queryClient = useQueryClient()
  const { user } = useAuthStore()

  const [activeTab, setActiveTab] = useState<'board' | 'list'>('board')
  const [isCreateOpen, setIsCreateOpen] = useState(false)
  const [isMembersOpen, setIsMembersOpen] = useState(false)
  const [isDetailOpen, setIsDetailOpen] = useState(false)
  const [editingTask, setEditingTask] = useState<TaskItem | null>(null)
  const [activeTask, setActiveTask] = useState<TaskItem | null>(null)
  const [errorMessage, setErrorMessage] = useState<string | null>(null)

  const columnsStorageKey = `pmai_board_cols_${projectId}`
  const [collapsed, setCollapsed] = useState(() => readCollapsedColumns(columnsStorageKey))

  // Bộ lọc linh hoạt: Từ khóa, Thành viên được chọn, Bộ lọc nhanh
  const [searchKeyword, setSearchKeyword] = useState('')
  const [selectedAssigneeId, setSelectedAssigneeId] = useState<string | null>(null)
  const [quickFilter, setQuickFilter] = useState<'all' | 'my' | 'high_priority'>('all')

  const [label, setLabel] = useState('')
  const [page, setPage] = useState(1)
  const [filters, setFilters] = useState({ search: '', label: '' })
  useEffect(() => {
    if (filters.search === searchKeyword.trim() && filters.label === label.trim()) return
    const timer = window.setTimeout(() => {
      setFilters({ search: searchKeyword.trim(), label: label.trim() })
      setPage(1)
    }, 250)
    return () => window.clearTimeout(timer)
  }, [searchKeyword, label, filters])
  const pageSize = 20
  const taskFilters = {
    ...filters,
    assigneeId: (quickFilter === 'my' ? user?.id : selectedAssigneeId) ?? undefined,
    priority: quickFilter === 'high_priority' ? 'High' as const : undefined,
  }
  const taskPageKey = ['tasks', projectId, page, taskFilters]

  // Lắng nghe sự kiện click nút Create ở top navbar
  useEffect(() => {
    const handleOpenCreate = () => setIsCreateOpen(true)
    window.addEventListener('pmai-open-create-task', handleOpenCreate)
    return () => window.removeEventListener('pmai-open-create-task', handleOpenCreate)
  }, [])

  const sensors = useSensors(
    useSensor(PointerSensor, {
      activationConstraint: {
        distance: 5,
      },
    }),
  )

  // Lấy chi tiết thông tin dự án
  const {
    data: project,
    isLoading: isProjectLoading,
    isError: isProjectError,
    error: projectError,
  } = useQuery({
    queryKey: ['project', projectId],
    queryFn: () => getProject(projectId!),
    enabled: !!projectId,
  })

  // Lấy danh sách task thực tế của dự án
  const {
    data: taskPage,
    isLoading: isTasksLoading,
    isError: isTasksError,
    error: tasksError,
  } = useQuery({
    queryKey: taskPageKey,
    queryFn: () => getTaskPage(projectId, page, pageSize, taskFilters),
    enabled: !!projectId,
  })

  const tasks = taskPage?.items ?? []
  const pages = Math.max(1, Math.ceil((taskPage?.totalCount ?? 0) / pageSize))
  useEffect(() => {
    if (taskPage && page > pages) setPage(pages)
  }, [taskPage, page, pages])

  const dashboard = useQuery({
    queryKey: ['dashboard', projectId],
    queryFn: () => getProjectDashboard(projectId!),
    enabled: !!projectId,
    retry: false,
    refetchInterval: 30000,
  })
  const sprint = dashboard.data?.activeSprint

  // Mở modal chi tiết & sửa task (PMS-158)
  const handleOpenEdit = (task: TaskItem) => {
    setEditingTask(task)
    setIsDetailOpen(true)
  }

  // Đổi trạng thái nhanh từ dropdown thẻ task (PMS-158)
  const handleChangeStatus = (taskId: string, status: TaskStatus) => {
    const task = tasks.find((item) => item.id === taskId)
    if (task) statusMutation.mutate({ taskId, status, version: task.version })
  }

  // Mutation cập nhật trạng thái Task
  const statusMutation = useMutation({
    mutationFn: ({ taskId, status, version }: { taskId: string; status: TaskStatus; version?: number }) =>
      updateTaskStatus(taskId, status, version),
    onMutate: async ({ taskId, status }) => {
      setErrorMessage(null)
      await queryClient.cancelQueries({ queryKey: ['tasks', projectId] })
      const previous = tasks.find(item => item.id === taskId)
      queryClient.setQueryData<typeof taskPage>(taskPageKey, old => old && ({
        ...old, items: old.items.map(item => item.id === taskId ? { ...item, status } : item),
      }))
      return { previous, key: taskPageKey }
    },
    onError: (err, { taskId }, context) => {
      const previous = context?.previous
      if (previous) {
        queryClient.setQueryData<typeof taskPage>(context.key, old => old && ({
          ...old, items: old.items.map(item => item.id === taskId ? previous : item),
        }))
      }
      setErrorMessage(
        err instanceof ApiError && err.status === 409
          ? 'Công việc đã thay đổi. Hãy kiểm tra trạng thái mới trên bảng trước khi thử lại.'
          : `Lỗi cập nhật trạng thái: ${err.message}`,
      )
    },
    onSettled: () => {
      queryClient.invalidateQueries({ queryKey: ['tasks', projectId] })
      queryClient.invalidateQueries({ queryKey: ['dashboard', projectId] })
    },
  })

  const isViewer = project?.myRole === 'Viewer' || !!project?.archivedAt

  function toggleColumnCollapse(id: TaskStatus) {
    const next = collapsed.includes(id) ? collapsed.filter((status) => status !== id) : [...collapsed, id]
    setCollapsed(next)
    try {
      localStorage.setItem(columnsStorageKey, JSON.stringify(next.map((status) => ({ id: status, isCollapsed: true }))))
    } catch {
      // Collapsing still works for this session when storage is full or blocked.
    }
  }

  // Danh sách avatar thành viên được sinh ĐỘNG từ project.members
  const dynamicMemberList = useMemo(() => {
    const members = project?.members || []
    const palette = ['avatar-navy', 'avatar-cyan', 'avatar-red', 'avatar-green', 'avatar-blue', 'avatar-purple']
    return members.map((m, idx) => {
      const name = m.displayName || m.userId
      const initials = name
        .split(' ')
        .map((w) => w[0])
        .join('')
        .slice(0, 2)
        .toUpperCase()
      return {
        userId: m.userId,
        name,
        role: m.role,
        initials,
        colorClass: palette[idx % palette.length],
      }
    })
  }, [project?.members])

  const handleDragStart = (event: DragStartEvent) => {
    if (isViewer) return
    const currentTask = tasks.find((t) => t.id === event.active.id)
    if (currentTask) setActiveTask(currentTask)
  }

  const handleDragEnd = (event: DragEndEvent) => {
    setActiveTask(null)
    if (isViewer) return
    const { active, over } = event
    if (!over) return

    const taskId = String(active.id)
    const task = tasks.find((t) => t.id === taskId)
    if (!task) return

    const target = tasks.find((item) => item.id === over.id)?.status ?? over.id
    const column = BOARD_COLUMNS.find(({ id }) => id === target)
    if (column && column.id !== task.status) {
      statusMutation.mutate({ taskId, status: column.id, version: (activeTask ?? task).version })
    }
  }

  if (isProjectLoading) {
    return (
      <div className="board-page-main-wrapper">
        <div className="status-state-box">
          <div className="spinner" />
          <p className="state-description-text">Đang tải không gian dự án...</p>
        </div>
      </div>
    )
  }

  if (isProjectError || !project) {
    const errorText =
      (projectError instanceof Error ? projectError.message : '') ||
      (tasksError instanceof Error ? tasksError.message : '') ||
      'Không tìm thấy dự án'

    return (
      <div className="board-page-main-wrapper">
        <div className="status-state-box">
          <h2 style={{ color: '#e12238', marginBottom: '8px' }}>Không thể tải dự án</h2>
          <p className="state-description-text">{errorText}</p>
          <Link to="/projects" className="action-button-neutral">
            ← Quay về danh sách dự án
          </Link>
        </div>
      </div>
    )
  }

  return (
    <div className="board-page-main-wrapper">
      {/* 1. Header khu vực dự án */}
      <div className="space-header-container">
        <div className="breadcrumbs-navigation">
          <Link to="/projects" style={{ textDecoration: 'none', color: 'inherit' }}>
            Spaces
          </Link>
          <span className="breadcrumb-separator">/</span>
          <span>{project.name}</span>
        </div>

        <div className="space-headline-row">
          <div className="space-identity-box">
            <span className="space-color-badge">
              <span className="color-badge-inner" />
            </span>
            <h1 className="space-primary-title">{project.name}</h1>

            <button
              type="button"
              onClick={() => setIsMembersOpen(true)}
              className="members-counter-btn"
              title={`Thành viên: ${project.members.length} người`}
            >
              <UsersGroupIcon />
            </button>

            <span className={`role-badge-tag role-${project.myRole}`} title="Vai trò của bạn">
              {project.myRole}
            </span>
          </div>

          <div className="space-top-actions">
            <button
              type="button"
              onClick={() => setIsCreateOpen(true)}
              className="primary-accent-btn"
              disabled={isViewer}
              title="Tạo công việc"
            >
              <PlusIcon />
              <span>Tạo việc</span>
            </button>
            <button type="button" className="ghost-icon-button" title="Chia sẻ">
              <ShareIcon />
            </button>
            <button type="button" className="ghost-icon-button" title="Mở rộng">
              <FullscreenIcon />
            </button>
          </div>
        </div>

        {/* 2. Dải Tabs chuyển đổi chế độ xem linh hoạt */}
        <div className="view-mode-tabs-bar">
          <Link to={`/projects/${project.id}/dashboard`} className="view-mode-tab-item">
            Tổng quan
          </Link>
          <Link to={`/projects/${project.id}/settings`} className="view-mode-tab-item">
            Dự án và mốc thời gian
          </Link>
          <button
            type="button"
            onClick={() => setActiveTab('list')}
            className={`view-mode-tab-item ${activeTab === 'list' ? 'active' : ''}`}
          >
            Danh sách việc (Backlog/List)
          </button>
          <button
            type="button"
            onClick={() => setActiveTab('board')}
            className={`view-mode-tab-item ${activeTab === 'board' ? 'active' : ''}`}
          >
            Bảng Kanban (Board)
          </button>
        </div>
      </div>

      {/* 3. Toolbar bộ lọc & công cụ linh hoạt */}
      <div className="board-toolbar-strip">
        <div className="toolbar-left-controls">
          {/* Ô tìm kiếm bảng board */}
          <div className="board-search-container">
            <SearchIcon className="search-icon-inside" />
            <input
              type="text"
              aria-label="Tìm công việc theo mã, tiêu đề, mô tả hoặc người thực hiện"
              maxLength={200}
              placeholder="Mã, tiêu đề, mô tả…"
              value={searchKeyword}
              onChange={(e) => setSearchKeyword(e.target.value)}
              className="board-search-input"
            />
            {searchKeyword && (
              <button
                type="button"
                onClick={() => setSearchKeyword('')}
                aria-label="Xóa từ khóa"
                className="search-clear-btn"
              >
                ✕
              </button>
            )}
          </div>

          <label>Nhãn <input className="form-input" value={label} maxLength={100}
            onChange={e => setLabel(e.target.value)} placeholder="Lọc theo nhãn" /></label>
          {/* Bộ lọc Avatar người dùng SINH ĐỘNG từ project.members */}
          <div className="avatar-filters-cluster">
            {dynamicMemberList.map((m) => {
              const isSelected = selectedAssigneeId === m.userId
              return (
                <button
                  key={m.userId}
                  type="button"
                  onClick={() => {
                    setPage(1)
                    if (quickFilter === 'my') setQuickFilter('all')
                    setSelectedAssigneeId(isSelected ? null : m.userId)
                  }}
                  className={`avatar-filter-pill ${m.colorClass} ${isSelected ? 'is-selected' : ''}`}
                  title={`${m.name} (${m.role}) - Nhấn để ${isSelected ? 'bỏ lọc' : 'lọc'}`}
                >
                  {m.initials}
                </button>
              )
            })}
          </div>

          {/* Dropdown bộ lọc nhanh linh hoạt */}
          <select
            className="filter-dropdown-select"
            value={quickFilter}
            aria-label="Bộ lọc nhanh"
            onChange={(e) => {
              setPage(1)
              if (e.target.value === 'my') setSelectedAssigneeId(null)
              setQuickFilter(e.target.value as typeof quickFilter)
            }}
          >
            <option value="all">Tất cả công việc</option>
            <option value="my">Chỉ việc của tôi</option>
            <option value="high_priority">Việc khẩn cấp (High)</option>
          </select>
        </div>

        <div className="toolbar-right-controls">
          {dashboard.isError ? (
            <div role="alert">Không thể tải Sprint và tiến độ dự án. <button type="button" onClick={() => void dashboard.refetch()}>Thử lại</button></div>
          ) : dashboard.data ? (
            <div className="board-sprint-summary">
              <div className="sprint-status-tag">
                <SprintIcon />
                <span>{sprint ? `Sprint đang chạy · ${sprint.name} · ${sprint.completedTasks}/${sprint.totalTasks} việc hoàn thành` : 'Chưa có Sprint đang chạy'}</span>
              </div>
              <span>Toàn dự án · {dashboard.data.tasks.done}/{dashboard.data.tasks.total} việc hoàn thành ({dashboard.data.tasks.completionPercent}%)</span>
            </div>
          ) : <span role="status">Đang tải Sprint và tiến độ dự án…</span>}

        </div>
      </div>

      {errorMessage && (
        <div className="system-notice-alert error">
          <span>{errorMessage}</span>
          <button
            type="button"
            onClick={() => setErrorMessage(null)}
            className="alert-close-btn"
          >
            ✕
          </button>
        </div>
      )}

      {isTasksError && <div className="system-notice-alert error" role="alert">
        {tasksError.message} <button type="button" onClick={() => void queryClient.invalidateQueries({ queryKey: taskPageKey })}>Thử lại</button>
      </div>}
      <nav className="task-pagination" aria-label="Phân trang công việc">
        <button className="btn btn-secondary" disabled={isTasksLoading || page <= 1} onClick={() => setPage(page - 1)}>Trang trước</button>
        <span role="status">{isTasksLoading ? 'Đang tải công việc…' : taskPage?.totalCount
          ? `Trang ${page}/${pages} · ${taskPage.totalCount} công việc` : 'Không tìm thấy công việc'}</span>
        <button className="btn btn-secondary" disabled={isTasksLoading || page >= pages} onClick={() => setPage(page + 1)}>Trang sau</button>
      </nav>

      {/* TAB 1: BẢNG KANBAN BOARD */}
      {activeTab === 'board' && (
        <DndContext
          sensors={sensors}
          onDragStart={handleDragStart}
          onDragEnd={handleDragEnd}
        >
          <div className="kanban-columns-container">
            {BOARD_COLUMNS.map((col) => (
              <KanbanColumn
                key={col.id}
                status={col.id}
                title={col.title}
                tasks={tasks.filter((task) => task.status === col.id)}
                isViewer={isViewer}
                isCollapsed={collapsed.includes(col.id)}
                onToggleCollapse={() => toggleColumnCollapse(col.id)}
                onQuickAdd={() => setIsCreateOpen(true)}
                onEditTask={handleOpenEdit}
                onChangeStatus={handleChangeStatus}
              />
            ))}
          </div>

          <DragOverlay>
            {activeTask ? <TaskCard task={activeTask} isViewer={isViewer} /> : null}
          </DragOverlay>
        </DndContext>
      )}

      {/* TAB 2: DANH SÁCH CÔNG VIỆC DẠNG BẢNG */}
      {activeTab === 'list' && (
        <div style={{ padding: '0 24px 24px 24px' }}>
          <div style={{ background: '#ffffff', border: '1px solid var(--border)', borderRadius: '8px', overflow: 'hidden' }}>
            <table style={{ width: '100%', borderCollapse: 'collapse', textAlign: 'left', fontSize: '0.875rem' }}>
              <thead style={{ background: '#f4f5f7', borderBottom: '1px solid var(--border)', color: 'var(--text-muted)', fontWeight: 600 }}>
                <tr>
                  <th style={{ padding: '10px 14px' }}>Mã & Tiêu đề công việc</th>
                  <th style={{ padding: '10px 14px' }}>Trạng thái</th>
                  <th style={{ padding: '10px 14px' }}>Mức ưu tiên</th>
                  <th style={{ padding: '10px 14px' }}>Người thực hiện</th>
                  <th style={{ padding: '10px 14px' }}>Hạn hoàn thành</th>
                </tr>
              </thead>
              <tbody>
                {tasks.map((t, idx) => (
                  <tr key={t.id} style={{ borderBottom: '1px solid var(--border)', background: idx % 2 === 0 ? '#ffffff' : '#fafbfc' }}>
                    <td
                      style={{ padding: '10px 14px', fontWeight: 500, cursor: 'pointer' }}
                      onClick={() => handleOpenEdit(t)}
                      title="Nhấn để xem chi tiết & sửa công việc"
                    >
                      <div style={{ display: 'flex', alignItems: 'center', gap: '8px' }}>
                        <span style={{ color: '#36b37e' }}>🔖</span>
                        <span style={{ color: '#6b778c', fontSize: '0.78rem' }}>{t.id}</span>
                        <span style={{ color: '#0c66e4', textDecoration: 'none' }}>{t.title}</span>
                      </div>
                    </td>
                    <td style={{ padding: '10px 14px' }}>
                      <select
                        value={t.status}
                        onChange={(e) => handleChangeStatus(t.id, e.target.value as TaskStatus)}
                        disabled={isViewer}
                        className="form-select"
                        style={{ padding: '3px 8px', fontSize: '0.8rem', width: 'auto' }}
                      >
                        <option value="Todo">To Do</option>
                        <option value="InProgress">In Progress</option>
                        <option value="Done">Done</option>
                      </select>
                    </td>
                    <td style={{ padding: '10px 14px' }}>
                      <span className={`priority-badge priority-${t.priority}`}>
                        {t.priority}
                      </span>
                    </td>
                    <td style={{ padding: '10px 14px' }}>
                      {t.assigneeName || t.assigneeId || 'Chưa gán'}
                    </td>
                    <td style={{ padding: '10px 14px', color: 'var(--text-muted)' }}>
                      {t.dueDate ? new Date(t.dueDate).toLocaleDateString('vi-VN') : '—'}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {/* Modals */}
      <CreateTaskModal
        isOpen={isCreateOpen && !isViewer}
        onClose={() => setIsCreateOpen(false)}
        projectId={project.id}
        members={project.members || []}
      />

      <ProjectMembersModal
        isOpen={isMembersOpen}
        onClose={() => setIsMembersOpen(false)}
        projectId={project.id}
        members={project.members || []}
        myRole={project.myRole}
        isArchived={!!project.archivedAt}
      />

      {/* PMS-158: Modal chi tiết & sửa task + mức rủi ro AI */}
      <TaskDetailModal
        key={editingTask?.id}
        canManage={!project.archivedAt && (project.myRole === 'Owner' || project.myRole === 'Admin')}
        isOpen={isDetailOpen}
        task={editingTask}
        members={project.members || []}
        isViewer={isViewer}
        onClose={() => {
          setIsDetailOpen(false)
          setEditingTask(null)
        }}
      />
    </div>
  )
}
