import { useAuthStore } from '../stores/authStore.ts'
import type { AuthTokens, ProblemDetails } from '../types/auth.ts'

export const API_BASE_URL = (import.meta.env.VITE_API_URL as string | undefined) || 'http://localhost:5046'
export const IS_MOCK = (import.meta.env.VITE_USE_MOCK as string | undefined) === 'true'

export class ApiError extends Error {
  status: number
  problemDetails?: ProblemDetails

  constructor(status: number, message: string, problemDetails?: ProblemDetails) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.problemDetails = problemDetails
  }
}

const pendingRefresh = new WeakMap<AuthTokens, Promise<string | null>>()

async function requestRefreshToken(tokens: AuthTokens): Promise<string | null> {
  const res = await fetch(`${API_BASE_URL}/api/auth/refresh`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ refreshToken: tokens.refreshToken }),
  })
  if (!res.ok) {
    if (res.status === 401 || res.status === 403) {
      if (useAuthStore.getState().tokens === tokens) useAuthStore.getState().logout()
      return null
    }
    throw new ApiError(res.status, 'Không thể làm mới phiên đăng nhập.')
  }

  const data = (await res.json()) as AuthTokens
  if (useAuthStore.getState().tokens !== tokens) return null
  useAuthStore.setState({ tokens: data })
  return data.accessToken
}

export async function refreshAccessToken(rejectedToken: string, sessionVersion: number) {
  const state = useAuthStore.getState()
  const tokens = state.tokens
  if (!tokens || state.sessionVersion !== sessionVersion) return null
  if (tokens.accessToken !== rejectedToken) return tokens.accessToken

  let pending = pendingRefresh.get(tokens)
  if (!pending) {
    pending = requestRefreshToken(tokens).finally(() => pendingRefresh.delete(tokens))
    pendingRefresh.set(tokens, pending)
  }
  return pending
}

export async function apiClient<T>(
  endpoint: string,
  options: RequestInit = {},
  isRetry = false,
  responseType: 'json' | 'blob' = 'json',
): Promise<T> {
  const url = endpoint.startsWith('http') ? endpoint : `${API_BASE_URL}${endpoint}`
  const headers = new Headers(options.headers || {})

  if (!headers.has('Content-Type') && !(options.body instanceof FormData)) {
    headers.set('Content-Type', 'application/json')
  }

  const { tokens, logout, sessionVersion } = useAuthStore.getState()
  if (tokens?.accessToken && !headers.has('Authorization')) {
    headers.set('Authorization', `Bearer ${tokens.accessToken}`)
  }

  let response: Response
  try {
    response = await fetch(url, {
      ...options,
      headers,
    })
  } catch (networkError) {
    const message = networkError instanceof Error ? networkError.message : 'Lỗi kết nối mạng'
    throw new ApiError(0, `Không thể kết nối đến máy chủ: ${message}`)
  }

  if (response.status === 401 && !isRetry && tokens?.refreshToken && !endpoint.includes('/api/auth/')) {
    const newToken = await refreshAccessToken(tokens.accessToken, sessionVersion)
    if (newToken && useAuthStore.getState().tokens?.accessToken === newToken && useAuthStore.getState().sessionVersion === sessionVersion) {
      return apiClient<T>(endpoint, options, true, responseType)
    }
  }

  if (!response.ok) {
    let errorDetail = `Lỗi hệ thống (${response.status})`
    let problem: ProblemDetails | undefined

    try {
      problem = (await response.json()) as ProblemDetails
      if (problem.detail) {
        errorDetail = problem.detail
      } else if (problem.title) {
        errorDetail = problem.title
      } else if (problem.errors) {
        const firstErrorKey = Object.keys(problem.errors)[0]
        if (firstErrorKey && problem.errors[firstErrorKey]?.[0]) {
          errorDetail = problem.errors[firstErrorKey][0]
        }
      }
    } catch {
      // Body không phải JSON (ví dụ 502/504 HTML)
    }

    if (response.status === 401 && useAuthStore.getState().tokens === tokens) {
      logout()
    }

    throw new ApiError(response.status, errorDetail, problem)
  }

  if (response.status === 204 || response.headers?.get('content-length') === '0') {
    return {} as T
  }

  return (responseType === 'blob' ? response.blob() : response.json()) as Promise<T>
}
