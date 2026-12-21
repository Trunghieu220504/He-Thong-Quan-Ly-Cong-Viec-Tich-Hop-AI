import { useState } from 'react'
import { apiClient } from '../api/client'
export function WeeklyExport({projectId}:{projectId:string}) {
 const today=new Date().toISOString().slice(0,10)
 const [start,setStart]=useState(today)
 const [end,setEnd]=useState(today)
 const [busy,setBusy]=useState(false)
 const [error,setError]=useState('')
 async function download(format:string) {
   setBusy(true);setError('')
   try {
     const params=new URLSearchParams({start,end,timeZone:Intl.DateTimeFormat().resolvedOptions().timeZone,format})
     const blob=await apiClient<Blob>('/api/projects/'+projectId+'/reports/weekly?'+params,{},false,'blob')
     const url=URL.createObjectURL(blob)
     const link=document.createElement('a')
     link.href=url;link.download='weekly-report-'+start+'-'+end+'.'+format
     document.body.append(link);link.click();link.remove()
     setTimeout(()=>URL.revokeObjectURL(url),1000)
   }catch(err){setError(err instanceof Error?err.message:'Không thể xuất báo cáo.')}
   finally{setBusy(false)}
 }
 return <section className="dashboard-panel"><h2>Báo cáo tuần</h2><label>Từ ngày <input type="date" value={start} onChange={e=>setStart(e.target.value)}/></label> <label>Đến ngày <input type="date" value={end} min={start} onChange={e=>setEnd(e.target.value)}/></label>
 <button disabled={busy||!start||end<start} onClick={()=>download('csv')}>Tải CSV</button> <button disabled={busy||!start||end<start} onClick={()=>download('pdf')}>Tải PDF</button>
 {busy&&<p role="status">Đang xuất báo cáo…</p>}{error&&<p role="alert">{error}</p>}</section>
}