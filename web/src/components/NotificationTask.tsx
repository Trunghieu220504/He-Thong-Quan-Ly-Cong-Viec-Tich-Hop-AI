import { useEffect, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { getTaskById } from '../api/tasks'
import { getProject } from '../api/projects'
import { TaskDetailModal } from './TaskDetailModal'
export function NotificationTask() {
 const [id,setId]=useState('')
 useEffect(()=>{const open=(e:Event)=>setId((e as CustomEvent<{taskId:string}>).detail.taskId);window.addEventListener('pmai-open-task-detail',open);return()=>window.removeEventListener('pmai-open-task-detail',open)},[])
 const task=useQuery({queryKey:['notification-task',id],queryFn:()=>getTaskById(id),enabled:!!id,retry:false})
 const project=useQuery({queryKey:['project',task.data?.projectId],queryFn:()=>getProject(task.data!.projectId),enabled:!!id&&!!task.data,retry:false})
 if(!id)return null
 if(task.isError||project.isError)return <div role="alert">Không thể mở công việc. Công việc có thể đã bị xóa hoặc bạn đã mất quyền truy cập. <button onClick={()=>setId('')}>Đóng</button></div>
 if(!task.data||!project.data)return <p role="status">Đang mở công việc…</p>
 return <TaskDetailModal key={id} isOpen task={task.data} members={project.data.members} isViewer={project.data.myRole==='Viewer'} canManage={['Owner','Admin'].includes(project.data.myRole)} onClose={()=>setId('')}/>
}