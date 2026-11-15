import { useEffect, useState } from 'react'
import { ApiError, errorMessage, request } from '../api/registry'

type Alert = { id: string; state: string; severity: string; at: string }
type Status = {
  checkedUtc: string | null; sql: string; seq: string; collector: string; detection: string; analysis: string; retention: string
  staleCheckpoints: number | null; pending: number | null; failedRecently: number | null
  ingestAccepted: number; ingestUnavailable: number; exportFailures: number | null
  queueSize: number | null; queueCapacity: number | null; alerts: Alert[]
}

export function OperationsPage({ onUnauthorized }: { onUnauthorized: () => void }) {
  const [snapshot, setSnapshot] = useState<Status>()
  const [error, setError] = useState('')
  useEffect(() => {
    const abort = new AbortController()
    let timer: number | undefined
    async function poll() {
      try {
        const status = await request<Status>('/api/operations', {
          signal: AbortSignal.any([abort.signal, AbortSignal.timeout(8000)]),
        })
        if (abort.signal.aborted) return
        setSnapshot(status)
        setError('')
      } catch (failure) {
        if (abort.signal.aborted) return
        if (failure instanceof ApiError && failure.status === 401) onUnauthorized()
        setSnapshot(undefined)
        setError(errorMessage(failure))
      }
      if (!abort.signal.aborted) timer = window.setTimeout(() => { void poll() }, 15000)
    }
    void poll()
    return () => { abort.abort(); window.clearTimeout(timer) }
  }, [onUnauthorized])

  return <>
    <h1>Operations</h1>
    {error && <p role="alert">{error}</p>}
    {!snapshot && !error && <p role="status">Loading operational status…</p>}
    {snapshot && <section className="registry-panel">
      <h2>Dependency and worker status</h2>
      <p>{snapshot.checkedUtc ? 'Last checked ' + new Date(snapshot.checkedUtc).toLocaleString() : 'Awaiting the first operations check.'}</p>
      <dl className="incident-metrics">
        {[
          ['API', 'Responding'], ['SQL Server', snapshot.sql], ['Seq query', snapshot.seq], ['Collector', snapshot.collector],
          ['Detection', snapshot.detection], ['AI worker and queue', snapshot.analysis], ['Retention', snapshot.retention],
          ['Stale checkpoints', snapshot.staleCheckpoints], ['Pending AI runs', snapshot.pending],
          ['AI failures in the last hour', snapshot.failedRecently], ['Accepted OTLP requests', snapshot.ingestAccepted],
          ['Unavailable OTLP requests', snapshot.ingestUnavailable], ['Collector export failures', snapshot.exportFailures],
          ['Collector queue size', snapshot.queueSize], ['Collector queue capacity', snapshot.queueCapacity],
        ].map(([label, value]) => <div key={label}><dt>{label}</dt><dd>{value ?? 'Unknown'}</dd></div>)}
      </dl>
      <h2>Recent alerts</h2>
      {snapshot.alerts.length ? <ul className="registry-list">{[...snapshot.alerts].reverse().map(alert =>
        <li key={alert.id + alert.at}>{alert.id} · {alert.severity} · {alert.state} · {new Date(alert.at).toLocaleString()}</li>)}</ul>
        : <p>No alerts recorded by this replica.</p>}
    </section>}
  </>
}
