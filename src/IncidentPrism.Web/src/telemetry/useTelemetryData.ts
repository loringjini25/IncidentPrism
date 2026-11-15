import { useEffect, useState } from 'react'
import { ApiError, errorMessage, request } from '../api/registry'

export function useTelemetryData<T>(url: string, onUnauthorized: () => void, revision = 0) {
  const key = url + '|' + revision
  const [state, setState] = useState<{ key: string; data?: T; error?: string }>()
  useEffect(() => {
    if (!url) return
    const abort = new AbortController()
    request<T>(url, { signal: AbortSignal.any([abort.signal, AbortSignal.timeout(8000)]) }).then(
      data => { if (!abort.signal.aborted) setState({ key, data }) },
      error => {
        if (abort.signal.aborted) return
        if (error instanceof ApiError && error.status === 401) onUnauthorized()
        setState({ key, error: errorMessage(error) })
      },
    )
    return () => abort.abort()
  }, [key, url, onUnauthorized])
  return state?.key === key ? state : { data: undefined, error: undefined }
}
