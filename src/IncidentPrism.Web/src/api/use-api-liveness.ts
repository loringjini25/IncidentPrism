import { useEffect, useState } from 'react'
import { checkApiLiveness } from './liveness'

type ApiStatus = 'checking' | 'connected' | 'unavailable'

export function useApiLiveness() {
  const [status, setStatus] = useState<ApiStatus>('checking')
  const [checkedAt, setCheckedAt] = useState<Date | null>(null)
  const [request, setRequest] = useState(0)

  useEffect(() => {
    const controller = new AbortController()
    let nextCheck: number

    async function check() {
      let result: ApiStatus
      try {
        await checkApiLiveness(controller.signal)
        result = 'connected'
      } catch {
        result = 'unavailable'
      }

      if (controller.signal.aborted) return
      setStatus(result)
      setCheckedAt(new Date())
      nextCheck = window.setTimeout(check, 15000)
    }

    void check()

    return () => {
      controller.abort()
      window.clearTimeout(nextCheck)
    }
  }, [request])

  function refresh() {
    setStatus('checking')
    setRequest((current) => current + 1)
  }

  return { status, checkedAt, refresh }
}
