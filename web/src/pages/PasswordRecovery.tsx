import { useState, type FormEvent } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { apiClient } from '../api/client'

export function PasswordRecovery({ reset }: { reset: boolean }) {
  const [params] = useSearchParams()
  const [pending, setPending] = useState(false)
  const [success, setSuccess] = useState('')
  const [error, setError] = useState('')
  const invalidLink = reset && !params.get('token')
  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault()
    if (pending || invalidLink) return
    const fields = new FormData(e.currentTarget)
    const email = String(fields.get('email')).trim()
    const newPassword = fields.get('password')
    if (reset && newPassword !== fields.get('confirm')) { setError('Hai mật khẩu chưa khớp.'); return }
    setPending(true)
    setError('')
    try {
      await apiClient('/api/auth/password/' + (reset ? 'reset' : 'forgot'), {
        method: 'POST', body: JSON.stringify(reset ? { email, token: params.get('token'), newPassword } : { email }),
      })
      setSuccess(reset ? 'Đã đặt lại mật khẩu. Bạn có thể đăng nhập.' : 'Nếu email tồn tại, hướng dẫn đặt lại mật khẩu sẽ được gửi.')
    } catch (err) { setError(err instanceof Error ? err.message : 'Không thể kết nối máy chủ.') }
    finally { setPending(false) }
  }
  return <main className="auth-wrapper"><section className="auth-card">
    <h1>{reset ? 'Đặt lại mật khẩu' : 'Quên mật khẩu'}</h1>
    {invalidLink && <p role="alert">Liên kết thiếu mã đặt lại mật khẩu.</p>}
    {error && <p role="alert">{error}</p>}
    {success && <p role="status">{success}</p>}
    {!success && !invalidLink && <form onSubmit={submit}>
      <label className="form-group">Email<input className="form-input" type="email" name="email" autoComplete="email" required maxLength={254} defaultValue={params.get('email') ?? ''}/></label>
      {reset && <><label className="form-group">Mật khẩu mới (8–72 ký tự)<input className="form-input" name="password" type="password" autoComplete="new-password" required minLength={8} maxLength={72}/></label>
        <label className="form-group">Nhập lại mật khẩu<input className="form-input" name="confirm" type="password" autoComplete="new-password" required/></label></>}
      <button className="btn btn-primary" disabled={pending}>{pending ? 'Đang gửi…' : reset ? 'Lưu mật khẩu' : 'Gửi hướng dẫn'}</button>
    </form>}
    {reset && !success && <p><Link to="/forgot-password">Yêu cầu liên kết mới</Link></p>}
    <p><Link to="/login">Quay lại đăng nhập</Link></p>
  </section></main>
}
