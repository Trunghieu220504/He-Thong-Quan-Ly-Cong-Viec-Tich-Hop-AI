import { useState, type FormEvent } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { IS_MOCK } from '../api/client.ts'
import { addProjectMember, removeProjectMember, updateProjectMemberRole } from '../api/projects.ts'
import type { ProjectMember, ProjectRole } from '../types/project.ts'

interface Props {
  isOpen: boolean
  onClose: () => void
  projectId: string
  members: ProjectMember[]
  myRole: ProjectRole
  isArchived?: boolean
}

type MemberChange =
  | { type: 'add'; email: string; role: ProjectRole }
  | { type: 'role'; userId: string; role: ProjectRole }
  | { type: 'remove'; userId: string }

export function ProjectMembersModal({ isOpen, onClose, projectId, members, myRole, isArchived }: Props) {
  const [email, setEmail] = useState('')
  const [role, setRole] = useState<ProjectRole>('Member')
  const client = useQueryClient()
  const canManage = !isArchived && (myRole === 'Owner' || myRole === 'Admin')
  const roles: ProjectRole[] = myRole === 'Owner' ? ['Admin', 'Member', 'Viewer'] : ['Member', 'Viewer']
  const change = useMutation({
    mutationFn: (command: MemberChange) => {
      if (command.type === 'add') return addProjectMember(projectId, { email: command.email, role: command.role })
      if (command.type === 'role') return updateProjectMemberRole(projectId, command.userId, command.role)
      return removeProjectMember(projectId, command.userId)
    },
    onSuccess: async (_, command) => {
      if (command.type === 'add') {
        setEmail('')
        setRole('Member')
      }
      await Promise.all([
        client.invalidateQueries({ queryKey: ['project', projectId] }),
        client.invalidateQueries({ queryKey: ['projects'] }),
      ])
    },
  })

  if (!isOpen) return null

  function addMember(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (email.trim() && canManage) {
      change.mutate({ type: 'add', email: email.trim(), role: roles.includes(role) ? role : 'Member' })
    }
  }

  return (
    <div className="modal-backdrop">
      <div className="modal-content" role="dialog" aria-modal="true" aria-labelledby="project-member-title">
        <div className="modal-header">
          <h2 id="project-member-title">Thành viên dự án ({members.length})</h2>
          <button type="button" onClick={onClose} className="btn btn-secondary btn-sm" aria-label="Đóng thành viên">✕</button>
        </div>
        <div className="modal-body">
          {change.isError && <p className="alert alert-error" role="alert">{change.error.message}</p>}
          {canManage && (
            <form onSubmit={addMember}>
              <fieldset disabled={change.isPending}>
                <label className="form-group">Email thành viên
                  <input className="form-input" type="email" required value={email} onChange={event => setEmail(event.target.value)} />
                </label>
                <label className="form-group">Vai trò mới
                  <select className="form-select" value={roles.includes(role) ? role : 'Member'} onChange={event => setRole(event.target.value as ProjectRole)}>
                    {roles.map(item => <option key={item}>{item}</option>)}
                  </select>
                </label>
                <button type="submit" className="btn btn-primary">Thêm thành viên</button>
              </fieldset>
            </form>
          )}
          <ul className="dashboard-project-list">
            {members.map(member => {
              const name = member.displayName || member.userId
              const editable = canManage && !IS_MOCK && member.role !== 'Owner' && (myRole === 'Owner' || member.role !== 'Admin')
              return (
                <li key={member.userId}>
                  <span>{name} · {member.role}</span>
                  {editable && (
                    <div className="dashboard-actions">
                      <select aria-label={`Vai trò của ${name}`} className="form-select" value={member.role}
                        disabled={change.isPending}
                        onChange={event => change.mutate({ type: 'role', userId: member.userId, role: event.target.value as ProjectRole })}>
                        {roles.map(item => <option key={item}>{item}</option>)}
                      </select>
                      <button type="button" className="btn btn-secondary" disabled={change.isPending}
                        onClick={() => {
                          if (window.confirm(`Gỡ ${name} khỏi dự án?`)) change.mutate({ type: 'remove', userId: member.userId })
                        }}>
                        Gỡ
                      </button>
                    </div>
                  )}
                </li>
              )
            })}
          </ul>
        </div>
      </div>
    </div>
  )
}
