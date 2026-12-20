import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { apiClient } from '../api/client'
import { useAuthStore } from '../stores/authStore'
interface Comment { id:string; authorId:string; body:string; createdAtUtc:string }
interface Audit { id:string; action:string; actorId:string; createdAtUtc:string }
export function TaskCollaboration({id,readOnly,manager}:{id:string;readOnly:boolean;manager:boolean}) {
  const [page,setPage]=useState(1)
  const [auditPage,setAuditPage]=useState(1)
  const [body,setBody]=useState('')
  const [editing,setEditing]=useState<string|null>(null)
  const user=useAuthStore(s=>s.user)
  const client=useQueryClient()
  const comments=useQuery({queryKey:['comments',id,page],queryFn:()=>apiClient<{items:Comment[];totalCount:number}>('/api/tasks/'+id+'/comments?page='+page+'&pageSize=20')})
  const audit=useQuery({queryKey:['audit',id,auditPage],queryFn:()=>apiClient<Audit[]>('/api/tasks/'+id+'/audit?page='+auditPage+'&pageSize=20')})
  const save=useMutation({mutationFn:({url,method,body}:{url:string;method:string;body?:string})=>apiClient(url,{method,body:body===undefined?undefined:JSON.stringify({body})}),onSuccess:()=>{
    setEditing(null);setBody('')
    void client.invalidateQueries({queryKey:['comments',id]})
    void client.invalidateQueries({queryKey:['audit',id]})
  }})
  return <section aria-label="Cộng tác công việc">
    <h3>Bình luận</h3>
    {save.isError && <p role="alert">{save.error.message}</p>}
    {comments.isPending?<p role="status">Đang tải bình luận…</p>:comments.isError?<p role="alert">{comments.error.message}<button type="button" onClick={()=>comments.refetch()}>Thử lại</button></p>:
      comments.data.items.length?comments.data.items.map(c=><article key={c.id}><p>{c.body}</p><small>{c.authorId} · {new Date(c.createdAtUtc).toLocaleString('vi-VN')}</small>
        {!readOnly && (manager||user?.id===c.authorId) && <><button type="button" onClick={()=>{setEditing(c.id);setBody(c.body)}}>Sửa bình luận</button><button type="button" disabled={save.isPending} onClick={()=>{if(confirm('Xóa bình luận?'))save.mutate({url:'/api/comments/'+c.id,method:'DELETE'})}}>Xóa bình luận</button></>}
      </article>):<p>Chưa có bình luận.</p>}
    <button type="button" disabled={page===1} onClick={()=>setPage(page-1)}>Bình luận trước</button>
    <button type="button" disabled={!comments.data||page*20>=comments.data.totalCount} onClick={()=>setPage(page+1)}>Bình luận sau</button>
    {!readOnly && <div><label>Bình luận<textarea className="form-input" value={body} onChange={e=>setBody(e.target.value)} maxLength={4000}/></label>
      <button type="button" disabled={!body.trim()||save.isPending} onClick={()=>save.mutate({url:editing?'/api/comments/'+editing:'/api/tasks/'+id+'/comments',method:editing?'PUT':'POST',body})}>{save.isPending?'Đang gửi…':editing?'Lưu bình luận':'Gửi bình luận'}</button>
      {editing && <button type="button" onClick={()=>{setEditing(null);setBody('')}}>Hủy sửa</button>}
    </div>}
    <h3>Lịch sử thay đổi</h3>
    {audit.isPending?<p role="status">Đang tải lịch sử…</p>:audit.isError?<p role="alert">{audit.error.message}<button type="button" onClick={()=>audit.refetch()}>Thử lại</button></p>:
      audit.data.length?<ol>{audit.data.map(a=><li key={a.id}>{new Date(a.createdAtUtc).toLocaleString('vi-VN')} · {a.action} · {a.actorId}</li>)}</ol>:<p>Chưa có lịch sử.</p>}
    <button type="button" disabled={auditPage===1} onClick={()=>setAuditPage(auditPage-1)}>Lịch sử trước</button><button type="button" disabled={!audit.data||audit.data.length<20} onClick={()=>setAuditPage(auditPage+1)}>Lịch sử sau</button>
  </section>
}