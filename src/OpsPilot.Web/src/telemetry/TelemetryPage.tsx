import { useState } from 'react'
import type { FormEvent } from 'react'
import { ApiError, change, errorMessage } from '../api/registry'
import type { Application, ApplicationDetails, Scope, Session } from '../api/registry'
import { SqlLogsPanel } from './SqlLogsPanel'
import { useTelemetryData } from './useTelemetryData'

type Service = { serviceRegistrationId: number; namespace: string; name: string; enabled: boolean }
type Signal = 'logs' | 'traces' | 'exceptions'
type EventRow = {
  id: string; timestamp: string; start: string | null; serviceId: number; service: string
  severity: string; message: string; traceId: string | null; spanId: string | null
  parentSpanId: string | null; properties: Record<string, string>
}
type Page = { items: EventRow[]; nextCursor: string | null }
type EvidenceLink = { trace: string; event: string; observed: string }

const levels = ['Verbose', 'Debug', 'Information', 'Warning', 'Error', 'Fatal']
const hour = 3_600_000

export function TelemetryPage({ session, onUnauthorized }: { session: Session; onUnauthorized: () => void }) {
  const preset = new URLSearchParams(window.location.hash.split('?')[1])
  const [appId, setAppId] = useState(preset.get('application') ?? '')
  const [scopeId, setScopeId] = useState(preset.get('scope') ?? '')
  const [evidence] = useState<EvidenceLink>(() => ({ trace: preset.get('trace') ?? '', event: preset.get('event') ?? '',
    observed: preset.get('observed') ?? '' }))
  const [origin, setOrigin] = useState(preset.get('origin') === 'sql' || preset.get('event')?.startsWith('sql-log-') ? 'sql' : 'seq')
  const [revision, setRevision] = useState(0)
  const apps = useTelemetryData<Application[]>('/api/applications', onUnauthorized)
  const details = useTelemetryData<ApplicationDetails>(appId ? '/api/applications/' + appId : '', onUnauthorized)
  const scope = details.data?.scopes.find(item => String(item.applicationEnvironmentId) === scopeId)
  const endpoint = scope ? '/api/scopes/' + scopeId : ''
  const services = useTelemetryData<Service[]>(endpoint ? endpoint + '/services' : '', onUnauthorized, revision)
  const errors = apps.error ?? details.error ?? services.error

  return <>
    <h1>Telemetry Explorer</h1>
    <section className="registry-panel">
      <h2>Application scope</h2>
      <div className="registry-form">
        <label>Application<select value={appId} onChange={event => { setAppId(event.target.value); setScopeId('') }}>
          <option value="">Select an application</option>
          {apps.data?.map(app => <option value={app.applicationId} key={app.applicationId}>{app.displayName}</option>)}
        </select></label>
        <label>Environment<select value={scopeId} onChange={event => setScopeId(event.target.value)} disabled={!details.data}>
          <option value="">Select an environment</option>
          {details.data?.scopes.map(item => <option value={item.applicationEnvironmentId} key={item.applicationEnvironmentId}>{item.displayName}</option>)}
        </select></label>
        {scope && <label>Telemetry source<select value={origin} onChange={event => setOrigin(event.target.value)}>
          <option value="seq">OpenTelemetry / Seq</option>
          <option value="sql">SQL Server application logs</option>
        </select></label>}
      </div>
      {errors && <p role="alert">{errors}</p>}
      {!errors && (!apps.data || (appId && !details.data) || (scope && !services.data)) && <p role="status">Loading registry…</p>}
      {apps.data?.length === 0 && <p>No accessible applications.</p>}
    </section>
    {scope && origin === 'sql' && <SqlLogsPanel key={scopeId} scope={scope.applicationEnvironmentId} session={session}
      onUnauthorized={onUnauthorized}
      logReference={scopeId === preset.get('scope') && appId === preset.get('application') ? evidence.event : undefined} />}
    {scope && origin === 'seq' && <ScopeExplorer key={scopeId} scope={scope} session={session}
      evidence={scopeId === preset.get('scope') && appId === preset.get('application') &&
        !evidence.event.startsWith('sql-log-') ? evidence : undefined}
      services={services.data ?? []} archived={Boolean(details.data?.application.archivedUtc)}
      refresh={() => setRevision(current => current + 1)} onUnauthorized={onUnauthorized} />}
  </>
}

function ScopeExplorer({ scope, session, services, refresh, archived, onUnauthorized, evidence }: {
  scope: Scope; session: Session; services: Service[]; refresh: () => void; archived: boolean; onUnauthorized: () => void
  evidence?: EvidenceLink
}) {
  const base = '/api/scopes/' + scope.applicationEnvironmentId
  const evidenceTime = Date.parse(evidence?.observed ?? '')
  const [signal, setSignal] = useState<Signal>(evidence?.trace ? 'traces' : 'logs')
  const [trace, setTrace] = useState(evidence?.trace ?? '')
  const [query, setQuery] = useState(() => Number.isFinite(evidenceTime) ? new URLSearchParams({
    from: new Date(evidenceTime - hour / 12).toISOString(), to: new Date(evidenceTime + 1000).toISOString(),
  }).toString() : '')
  const [detail, setDetail] = useState(evidence?.trace ?? '')
  const [eventId, setEventId] = useState(evidence?.event ?? '')
  const [cursor, setCursor] = useState('')
  const [version, setVersion] = useState(0)
  const [operation, setOperation] = useState<{ error?: string; credential?: string }>()
  const [busy, setBusy] = useState(false)
  const overview = useTelemetryData<Page>(base + '/logs?limit=30', onUnauthorized, version)
  const path = base + '/' + signal + (detail ? '/' + detail : '')
  const result = useTelemetryData<Page>(query ? path + '?' + query + (cursor ? '&cursor=' + encodeURIComponent(cursor) : '') : '',
    onUnauthorized, version)
  const event = useTelemetryData<EventRow>(eventId && query ? base + '/logs/' + encodeURIComponent(eventId) + '?' + query : '', onUnauthorized)

  async function update(url: string, method: string, data: object) {
    setOperation(undefined)
    setBusy(true)
    try {
      const response = await change<{ token: string } | undefined>(session, url, method, data)
      setOperation({ credential: response?.token })
      refresh()
    } catch (error) {
      if (error instanceof ApiError && error.status === 401) onUnauthorized()
      setOperation({ error: errorMessage(error) })
    } finally {
      setBusy(false)
    }
  }

  function search(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    const to = new Date()
    const params = new URLSearchParams({ from: new Date(to.getTime() - Number(form.get('hours')) * hour).toISOString(),
      to: to.toISOString() })
    for (const key of ['serviceId', 'severity', 'traceId', 'exceptionType', 'text']) {
      const value = String(form.get(key) ?? '').trim()
      if (value) params.set(key, value)
    }
    setCursor('')
    setDetail('')
    setEventId('')
    setQuery(params.toString())
    setVersion(current => current + 1)
  }

  function follow(next: Signal, id: string) {
    const params = new URLSearchParams(query)
    const bounded = new URLSearchParams()
    for (const key of ['from', 'to']) {
      const value = params.get(key)
      if (value) bounded.set(key, value)
    }
    bounded.set('traceId', id)
    setTrace(id)
    setEventId('')
    setSignal(next)
    setCursor('')
    setDetail(next === 'traces' ? id : '')
    setQuery(bounded.toString())
  }

  function searchService(serviceId: number, next: Signal, now: number) {
    setSignal(next)
    setDetail('')
    setEventId('')
    setCursor('')
    setTrace('')
    setQuery(new URLSearchParams({ serviceId: String(serviceId), from: new Date(now - hour).toISOString(),
      to: new Date(now).toISOString() }).toString())
    setVersion(current => current + 1)
  }

  const distribution = levels.map(level => [level, result.data?.items.filter(item => item.severity === level).length ?? 0] as const)
  return <>
    <section className="registry-panel">
      <h2>Monitored services</h2>
      <p>Registration status shows whether a service can send telemetry.</p>
      {overview.error && <p role="alert">{overview.error}</p>}
      {overview.data && <p>Recent activity · {overview.data.items.length} of the latest 30 logs in the last hour ·
        {' '}{overview.data.items.filter(item => item.severity === 'Error' || item.severity === 'Fatal').length} errors</p>}
      {services.length === 0 ? <p>No monitored services.</p> : <ul className="registry-list">
        {services.map(service => <li key={service.serviceRegistrationId}>
          <strong>{service.namespace}/{service.name}</strong> · {service.enabled ? 'Ingestion enabled' : 'Ingestion disabled'}
          <button className="action-button telemetry-inline" onClick={() => searchService(service.serviceRegistrationId, 'logs', Date.now())}>Logs</button>
          <button className="action-button telemetry-inline" onClick={() => searchService(service.serviceRegistrationId, 'traces', Date.now())}>Traces</button>
          {session.isAdmin && (!archived || service.enabled) && <button className="action-button telemetry-inline" disabled={busy}
            onClick={() => void update(base + '/services/' + service.serviceRegistrationId, 'PUT', { enabled: !service.enabled })}>
            {service.enabled ? 'Disable' : 'Enable'}
          </button>}
        </li>)}
      </ul>}
      {session.isAdmin && !archived && <form className="registry-form" onSubmit={event => {
        event.preventDefault()
        const form = new FormData(event.currentTarget)
        void update(base + '/services', 'POST', { namespace: form.get('namespace'), name: form.get('name') })
      }}>
        <label>Service namespace<input name="namespace" maxLength={64} required /></label>
        <label>Service name<input name="name" maxLength={64} required /></label>
        <button className="action-button" disabled={busy}>Register service</button>
      </form>}
      {operation?.error && <p role="alert">{operation.error}</p>}
      {operation?.credential && <div role="status">
        <p>Copy this producer credential now. It is displayed once.</p>
        <code className="break-all">{operation.credential}</code>
        <button className="action-button telemetry-inline" onClick={() => setOperation(undefined)}>Hide credential</button>
      </div>}
    </section>

    <section className="registry-panel">
      <h2>Search telemetry</h2>
      <form className="registry-form" onSubmit={search}>
        <label>Signal<select value={signal} onChange={event => {
          setSignal(event.target.value as Signal); setQuery(''); setDetail(''); setCursor(''); setEventId('')
        }}><option value="logs">Logs</option><option value="traces">Traces</option><option value="exceptions">Exceptions</option></select></label>
        <label>Service<select name="serviceId"><option value="">All services</option>
          {services.map(service => <option value={service.serviceRegistrationId} key={service.serviceRegistrationId}>{service.name}</option>)}
        </select></label>
        <label>UTC range<select name="hours" defaultValue="1"><option value="1">Last hour</option><option value="6">Last 6 hours</option>
          <option value="24">Last 24 hours</option></select></label>
        {signal !== 'traces' && <label>Severity<select name="severity"><option value="">All levels</option>
          {levels.map(level => <option key={level}>{level}</option>)}</select></label>}
        <label>Trace ID<input name="traceId" value={trace} onChange={event => setTrace(event.target.value)} pattern="[a-fA-F0-9]{32}" /></label>
        {signal === 'exceptions' && <label>Exception type<input name="exceptionType" maxLength={120} /></label>}
        {signal === 'logs' && <label>Message contains<input name="text" maxLength={80} /></label>}
        <button className="action-button">Search</button>
      </form>

      {detail && <p>Trace <code className="break-all">{detail}</code> <button className="action-button telemetry-inline"
        onClick={() => follow('logs', detail)}>Related logs</button></p>}
      {eventId && query && <section><h3>Evidence log</h3>
        {event.error ? <p role="alert">{event.error}</p> : !event.data ? <p role="status">Loading evidence…</p> : <>
          <p>{event.data.severity} · {event.data.service} · {event.data.message}</p>
          <EventProperties item={event.data} />
          {event.data.traceId && <button className="action-button" onClick={() => follow('traces', event.data!.traceId!)}>Open trace</button>}
        </>}
      </section>}
      {result.error && <p role="alert">{result.error}</p>}
      {query && !result.error && !result.data && <p role="status">Searching telemetry…</p>}
      {result.data?.items.length === 0 && <p>No telemetry in this page. Older events may have expired.</p>}
      {result.data && result.data.items.length > 0 && <>
        {signal === 'logs' && <p>Severity on this page · {distribution.filter(([, count]) => count > 0)
          .map(([level, count]) => level + ' ' + count).join(' · ')}</p>}
        {detail ? <SpanTree rows={result.data.items} /> :
          <ul className="registry-list">
            {result.data.items.map(item => <li key={item.id}>
              <details><summary><strong data-severity={item.severity}>{item.severity}</strong> · {item.service} · {item.message} ·
                {' '}{new Date(item.timestamp).toISOString()}</summary>
                <EventProperties item={item} />
                {item.traceId && <div className="registry-form">
                  <button className="action-button" onClick={() => follow('traces', item.traceId!)}>Open trace</button>
                  <CopyTrace id={item.traceId} />
                </div>}
              </details>
            </li>)}
          </ul>}
      </>}
      {result.data?.nextCursor && <button className="action-button" onClick={() => setCursor(result.data!.nextCursor!)}>Next page</button>}
      {cursor && <button className="action-button" onClick={() => setCursor('')}>First page</button>}
    </section>
  </>
}

function CopyTrace({ id }: { id: string }) {
  const [label, setLabel] = useState('Copy trace ID')
  return <button className="action-button" onClick={() => {
    if (!navigator.clipboard) { setLabel('Clipboard unavailable'); return }
    void navigator.clipboard.writeText(id).then(() => setLabel('Copied'), () => setLabel('Clipboard unavailable'))
  }}>{label}</button>
}

function EventProperties({ item }: { item: EventRow }) {
  return <dl className="telemetry-properties">
    {item.traceId && <><dt>Trace ID</dt><dd><code>{item.traceId}</code></dd></>}
    {item.spanId && <><dt>Span ID</dt><dd><code>{item.spanId}</code></dd></>}
    {Object.entries(item.properties).map(([name, value]) => <div key={name}><dt>{name}</dt><dd>{value}</dd></div>)}
  </dl>
}

function SpanTree({ rows }: { rows: EventRow[] }) {
  const order = [...rows].sort((left, right) => (left.start ?? '').localeCompare(right.start ?? ''))
  const ids = new Set(order.map(row => row.spanId))
  const seen = new Set<string>()
  function render(row: EventRow, depth: number) {
    if (seen.has(row.id)) return null
    seen.add(row.id)
    const duration = row.start ? Date.parse(row.timestamp) - Date.parse(row.start) : 0
    return <li key={row.id} style={{ paddingInlineStart: Math.min(depth, 8) * 12 }}>
      <details><summary>{row.service} · {row.message} · {duration} ms · {row.properties['opspilot.span.status'] ?? row.severity}
        {row.parentSpanId && !ids.has(row.parentSpanId) && ' · Parent outside this page or scope'}</summary>
        <EventProperties item={row} />
      </details>
      {row.spanId && <ul>{order.filter(child => child.parentSpanId === row.spanId).map(child => render(child, depth + 1))}</ul>}
    </li>
  }
  return <ul className="telemetry-tree">
    {order.filter(row => !row.parentSpanId || !ids.has(row.parentSpanId)).map(row => render(row, 0))}
    {order.map(row => render(row, 0))}
  </ul>
}
