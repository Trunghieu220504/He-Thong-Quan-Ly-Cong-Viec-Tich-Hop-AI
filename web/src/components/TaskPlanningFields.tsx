import { useId, useState } from 'react'
import type { TaskPlanning } from '../types/task.ts'

export function readTaskPlanning(form: HTMLFormElement): TaskPlanning {
  const fields = new FormData(form)
  return {
    estimatedHours: fields.get('hours') ? Number(fields.get('hours')) : null,
    progressPercent: Number(fields.get('progress')),
    labels: [...new Set(String(fields.get('labels') ?? '').split(',').map(label => label.trim().toLowerCase()).filter(Boolean))],
    subtasks: fields.getAll('childId').map(id => ({
      title: String(fields.get('childTitle-' + id)).trim(),
      done: fields.has('childDone-' + id),
    })),
  }
}

export function TaskPlanningFields({ task, disabled, done }: { task?: TaskPlanning; disabled?: boolean; done?: boolean }) {
  const id = useId()
  const [children, setChildren] = useState(() => (task?.subtasks ?? []).map((child, key) => ({ ...child, key })))
  const [nextKey, setNextKey] = useState(children.length)
  return (
    <fieldset className="task-planning-fields" disabled={disabled}>
      <legend>Kế hoạch công việc</legend>
      <div className="form-grid-row">
        <label className="form-group">Giờ ước lượng
          <input className="form-input" type="number" name="hours" min="0" max="1000" step="any" defaultValue={task?.estimatedHours ?? ''} />
        </label>
        <label className="form-group">Tiến độ (%)
          {done ? <input className="form-input" type="number" name="progress" value="100" readOnly /> :
            <input className="form-input" type="number" name="progress" min="0" max="100" step="1" required defaultValue={task?.progressPercent ?? 0} />}
        </label>
      </div>
      <label className="form-group">Nhãn (cách nhau bằng dấu phẩy)
        <input name="labels" className="form-input" pattern="[^,]{0,100}(,[^,]{0,101})*" title="Mỗi nhãn tối đa 100 ký tự" maxLength={1998} defaultValue={task?.labels?.join(', ')} />
      </label>
      <div className="task-checklist-heading">
        <strong>Công việc con ({children.length})</strong>
        {!disabled && <button type="button" className="btn btn-secondary btn-sm" disabled={children.length >= 100} onClick={() => {
          setChildren([...children, { key: nextKey, title: '', done: false }])
          setNextKey(nextKey + 1)
        }}>Thêm việc con</button>}
      </div>
      {children.map((child, index) => (
        <div className="task-checklist-row" key={child.key}>
          <input type="hidden" name="childId" value={child.key} />
          <input type="checkbox" name={'childDone-' + child.key} aria-label={'Hoàn thành việc con ' + (index + 1)} defaultChecked={child.done} />
          <label className="form-group" htmlFor={id + child.key}>Việc con {index + 1}
            <input id={id + child.key} className="form-input" name={'childTitle-' + child.key} defaultValue={child.title} required pattern=".*\S.*" maxLength={200} />
          </label>
          {!disabled && <button type="button" className="btn btn-secondary btn-sm" aria-label={'Xóa việc con ' + (index + 1)}
            onClick={() => setChildren(children.filter(item => item.key !== child.key))}>Xóa</button>}
        </div>
      ))}
    </fieldset>
  )
}
