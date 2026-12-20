import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { apiClient } from '../api/client'
import type { ProjectDetail } from '../types/project'
import type { ProjectSprint } from '../api/sprints'

type Sprint = ProjectSprint & { goal?: string; startDate?: string; endDate?: string }
interface Point { date: string; remaining: number }
interface Load { assigneeId?: string; tasks: number; remainingTasks: number; remainingHours?: number; workItemsWithUnknownHours: number }

function Metrics({ id, members }: { id: string; members: ProjectDetail['members'] }) {
  const base = '/api/sprints/'+id
  const load = useQuery({queryKey:['sprint-workload',id],queryFn:()=>apiClient<{assignees:Load[]}>(base+'/workload')})
  const history = useQuery({queryKey:['sprint-history',id],queryFn:()=>apiClient<{points:Point[]}>(base+'/burndown/history')})
  return <>
    <h4>Khối lượng theo thành viên</h4>
    {load.isPending ? <p role="status">Đang tải…</p> : load.isError ? <p role="alert">{load.error.message} <button onClick={()=>load.refetch()}>Thử lại</button></p> :
      load.data.assignees.length ? <ul>{load.data.assignees.map(row=><li key={row.assigneeId ?? 'none'}>
        {members.find(m=>m.userId===row.assigneeId)?.displayName || row.assigneeId || 'Chưa phân công'} · {row.remainingTasks}/{row.tasks} việc còn lại · {row.remainingHours ?? 'Chưa rõ'} giờ
        {row.workItemsWithUnknownHours > 0 && ' · '+row.workItemsWithUnknownHours+' việc thiếu ước lượng'}
      </li>)}</ul> : <p>Sprint chưa có công việc.</p>}
    <h4>Burndown · công việc còn lại theo ngày</h4>
    {history.isPending ? <p role="status">Đang tải biểu đồ…</p> : history.isError ? <p role="alert">{history.error.message} <button onClick={()=>history.refetch()}>Thử lại</button></p> :
      history.data.points.length ? <ol>{history.data.points.map(p=><li key={p.date}>{p.date} <meter min={0} max={Math.max(1,...history.data.points.map(v=>v.remaining))} value={p.remaining} aria-label={'Còn lại ngày '+p.date}/> {p.remaining} việc</li>)}</ol> : <p>Chưa có lịch sử Sprint.</p>}
  </>
}

export function SprintWorkspace({project}: {project:ProjectDetail}) {
  const client = useQueryClient()
  const [open,setOpen] = useState(false)
  const [selected,setSelected] = useState('')
  const [editing,setEditing] = useState<Sprint | null>(null)
  const base = '/api/projects/'+project.id+'/sprints'
  const list = useQuery({queryKey:['sprints',project.id],queryFn:()=>apiClient<Sprint[]>(base),enabled:open})
  const manager = project.myRole === 'Owner' || project.myRole === 'Admin'
  const save = useMutation({mutationFn:({url,method,body}:{url:string;method:string;body?:unknown}) =>
    apiClient(url,{method,body:body ? JSON.stringify(body):undefined}), onSuccess:async()=>{
      setEditing(null)
      await Promise.all([['sprints',project.id],['dashboard',project.id],['sprint-history'],['sprint-workload']].map(queryKey=>client.invalidateQueries({queryKey})))
    }})
  return <section className="dashboard-panel"><button className="action-button-neutral" aria-expanded={open} onClick={()=>setOpen(!open)}>Quản lý Sprint</button>
    {open && <><h3>Sprint của dự án</h3>
      {save.isError && <p role="alert">{save.error.message}</p>}
      {list.isPending ? <p role="status">Đang tải Sprint…</p> : list.isError ? <p role="alert">{list.error.message} <button onClick={()=>list.refetch()}>Thử lại</button></p> :
        list.data.length ? list.data.map(s=><article key={s.id}>
          <h4>{s.name} · {s.status}</h4><p>{s.goal}</p>
          <button onClick={()=>setSelected(selected===s.id?'':s.id)} aria-expanded={selected===s.id}>Khối lượng và burndown</button>
          {manager && s.status !== 'Completed' && <fieldset disabled={save.isPending}><legend>Thao tác Sprint</legend>
            <button onClick={()=>setEditing(s)}>Sửa</button>
            <form onSubmit={e=>{e.preventDefault(); const fields=new FormData(e.currentTarget);save.mutate({url:'/api/sprints/'+s.id+'/tasks',method:'POST',body:{taskId:fields.get('taskId')}})}}>
              <label>ID công việc <input name="taskId" required /></label><button>Thêm vào Sprint</button>
            </form>
            <ul>{s.tasks.map(task=><li key={task.taskId}>{task.taskId} <button type="button" onClick={()=>save.mutate({url:'/api/sprints/'+s.id+'/tasks/'+task.taskId,method:'DELETE'})}>Gỡ khỏi Sprint</button></li>)}</ul>
            {s.status==='Planned' && <button onClick={()=>{if(confirm('Xóa Sprint này?')) save.mutate({url:'/api/sprints/'+s.id,method:'DELETE'})}}>Xóa</button>}
            <button onClick={()=>{if(confirm('Đổi trạng thái Sprint này?')) save.mutate({url:'/api/sprints/'+s.id+(s.status==='Planned'?'/start':'/complete'),method:'POST'})}}>{s.status==='Planned'?'Bắt đầu':'Kết thúc'}</button>
          </fieldset>}
          {selected===s.id && <Metrics id={s.id} members={project.members}/>}
        </article>) : <p>Chưa có Sprint.</p>}
      {manager && <form key={editing?.id ?? list.dataUpdatedAt} onSubmit={e=>{
        e.preventDefault()
        const fields = new FormData(e.currentTarget)
        save.mutate({url:editing?'/api/sprints/'+editing.id:base,method:editing?'PUT':'POST',body:{
          name:fields.get('name'),goal:fields.get('goal') || null,startDate:fields.get('start') || null,endDate:fields.get('end') || null}})
      }}><fieldset disabled={save.isPending}><legend>{editing?'Sửa Sprint':'Tạo Sprint'}</legend>
        <label className="form-group">Tên Sprint<input className="form-input" name="name" required defaultValue={editing?.name}/></label>
        <label className="form-group">Mục tiêu<textarea className="form-input" name="goal" defaultValue={editing?.goal}/></label>
        <label className="form-group">Ngày bắt đầu<input type="date" name="start" defaultValue={editing?.startDate?.slice(0,10)}/></label>
        <label className="form-group">Ngày kết thúc<input type="date" name="end" defaultValue={editing?.endDate?.slice(0,10)}/></label>
        <button>{save.isPending?'Đang lưu…':'Lưu Sprint'}</button>{editing && <button type="button" onClick={()=>setEditing(null)}>Hủy</button>}
      </fieldset></form>}
    </>}
  </section>
}
