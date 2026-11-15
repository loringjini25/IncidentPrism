import { useEffect, useState } from 'react'
import type { FormEvent, ReactNode } from 'react'
import { ApiError, change, errorMessage, request } from '../api/registry'
import type { Application, ApplicationDetails, Scope, Session, User } from '../api/registry'
import { AnalysisPanel } from './AnalysisPanel'
import { IncidentKnowledge } from '../knowledge/KnowledgePage'

const statuses = ['Open', 'Acknowledged', 'Investigating', 'Resolved']
const severities = ['Low', 'Medium', 'High', 'Critical']
const ruleNames = ['', 'Repeated HTTP 500', 'SQL command timeout', 'Database connection failure', 'SQL Server Application Logs']
type Item = { id: number; service: string | null; title: string; status: number; severity: number; origin: number;
  rule: number | null; assignedUserId: number | null; assignee: string | null; openedUtc: string; updatedUtc: string; resolvedUtc: string | null }
type Detail = { incident: Item; description: string | null; version: string; canManage: boolean }
type Bucket = { label: string; count: number }
type Dashboard = {
  incidents: { status: Bucket[]; severity: Bucket[]; services: Bucket[]; recent: Item[];
    checkpoints: { rule: number; version: number; watermarkUtc: string; lastSuccessUtc: string | null }[] }
  worker: { state: string; lastSuccessUtc: string | null; lastError: string | null; durationMs: number;
    processed: number; deduplicated: number; created: number; leaseContention: number }
  asOfUtc: string; telemetryState: string; exceptionTrend: Bucket[]; exceptionTrendPartial: boolean
}
type TimelineEntry = { id: number; kind: string; occurredUtc: string; actor: string | null; note: string | null;
  from: number | null; to: number | null; assignee: string | null }
type Evidence = { id: number; sourceScopeId: number; sourceId: string; observedUtc: string; traceId: string | null; excerpt: string | null }
type Page<T> = { items: T[]; next: number | null }
type Service = { serviceRegistrationId: number; name: string }
type Rule = { code: number; enabled: boolean; settings: { threshold: number; windowSeconds: number; severity: number; version: number } }
type Result<T> = { data?: T; error?: string }

function useData<T>(url: string, onUnauthorized: () => void, revision = 0): Result<T> {
  const key = url + '|' + revision
  const [state, setState] = useState<(Result<T> & { key: string })>()
  useEffect(() => {
    if (!url) return
    const abort = new AbortController()
    request<T>(url, { signal: AbortSignal.any([abort.signal, AbortSignal.timeout(12000)]) }).then(
      data => { if (!abort.signal.aborted) setState({ key, data }) },
      error => {
        if (abort.signal.aborted) return
        if (error instanceof ApiError && error.status === 401) onUnauthorized()
        setState({ key, error: errorMessage(error) })
      },
    )
    return () => abort.abort()
  }, [key, url, onUnauthorized])
  return state?.key === key ? state : {}
}

function Data<T>({ result, children }: { result: Result<T>; children: (data: T) => ReactNode }) {
  if (result.error) return <p role="alert">{result.error}</p>
  return result.data === undefined ? <p role="status">Loading…</p> : children(result.data)
}

function Form({ label, onSubmit, children, confirm }: {
  label: string; onSubmit: (data: FormData) => Promise<unknown>; children?: ReactNode; confirm?: string
}) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (confirm && !window.confirm(confirm)) return
    const form = new FormData(event.currentTarget)
    setBusy(true)
    setError('')
    try { await onSubmit(form) }
    catch (failure) { setError(errorMessage(failure)) }
    finally { setBusy(false) }
  }
  return <form className="registry-form" onSubmit={submit}>{children}
    <button className="action-button" disabled={busy}>{busy ? 'Saving…' : label}</button>
    {error && <p role="alert">{error}</p>}
  </form>
}

export function IncidentsPage({ page, session, onUnauthorized }: {
  page: string; session: Session; onUnauthorized: () => void
}) {
  const params = new URLSearchParams(page.split('?')[1])
  const [appId, setApp] = useState(params.get('application') ?? '')
  const [scopeId, setScope] = useState(params.get('scope') ?? '')
  const applications = useData<Application[]>('/api/applications', onUnauthorized)
  const application = useData<ApplicationDetails>(appId ? '/api/applications/' + appId : '', onUnauthorized)
  const scope = application.data?.scopes.find(item => String(item.applicationEnvironmentId) === scopeId)
  const incidentId = /^incidents\/(\d+)$/.exec(page.split('?')[0])?.[1]
  const error = applications.error ?? application.error
  return <>
    <h1>Incidents</h1>
    <section className="registry-panel">
      <h2>Application scope</h2>
      {error && <p role="alert">{error}</p>}
      {!error && (!applications.data || (appId && !application.data)) && <p role="status">Loading registry…</p>}
      {applications.data?.length === 0 && <p>No accessible applications.</p>}
      <div className="registry-form">
        <label>Application<select value={appId} onChange={event => {
          setApp(event.target.value); setScope('')
          if (incidentId) window.location.hash = 'incidents?application=' + event.target.value
        }}>
          <option value="">Select an application</option>
          {applications.data?.map(app => <option key={app.applicationId} value={app.applicationId}>{app.displayName}</option>)}
        </select></label>
        <label>Environment<select value={scopeId} disabled={!application.data} onChange={event => {
          setScope(event.target.value)
          if (incidentId) window.location.hash = 'incidents?application=' + appId + '&scope=' + event.target.value
        }}>
          <option value="">Select an environment</option>
          {application.data?.scopes.map(item => <option key={item.applicationEnvironmentId} value={item.applicationEnvironmentId}>{item.displayName}</option>)}
        </select></label>
      </div>
      {scopeId && application.data && !scope && <p role="alert">This environment is unavailable or access was revoked.</p>}
    </section>
    {scope && <ScopeIncidents key={scopeId} scope={scope} application={application.data!.application}
      id={incidentId} timelineId={params.get('timeline')} session={session} onUnauthorized={onUnauthorized} />}
    {session.isAdmin && <RulePanel session={session} onUnauthorized={onUnauthorized} />}
  </>
}

function RulePanel({ session, onUnauthorized }: { session: Session; onUnauthorized: () => void }) {
  const [revision, setRevision] = useState(0)
  const rules = useData<Rule[]>('/api/detection/rules', onUnauthorized, revision)
  return <section className="registry-panel"><h2>Detection rules</h2>
    <Data result={rules}>{items => <ul className="registry-list">{items.map(rule => <li key={rule.code}>
      {ruleNames[rule.code]} · v{rule.settings.version} · {rule.settings.threshold} in {rule.settings.windowSeconds}s · {severities[rule.settings.severity]}
      <Form label={rule.enabled ? 'Disable rule' : 'Enable rule'} onSubmit={async () => {
        try { await change(session, '/api/detection/rules/' + rule.code, 'PUT', { enabled: !rule.enabled }) }
        catch (error) { if (error instanceof ApiError && error.status === 401) onUnauthorized(); throw error }
        setRevision(value => value + 1)
      }} />
    </li>)}</ul>}</Data>
  </section>
}

function ScopeIncidents({ scope, application, id, timelineId, session, onUnauthorized }: {
  scope: Scope; application: Application; id?: string; timelineId: string | null; session: Session; onUnauthorized: () => void
}) {
  const base = '/api/scopes/' + scope.applicationEnvironmentId + '/incidents'
  const [revision, setRevision] = useState(0)
  const [filter, setFilter] = useState('')
  const [page, setPage] = useState(1)
  const [historyAfter, setHistoryAfter] = useState(() => timelineId && /^\d{1,15}$/.test(timelineId) ? Math.max(0, Number(timelineId) - 1) : 0)
  const [evidenceAfter, setEvidenceAfter] = useState(0)
  const list = useData<{ items: Item[]; hasMore: boolean }>(id ? '' : base + '?page=' + page + '&' + filter, onUnauthorized, revision)
  const dashboard = useData<Dashboard>(id ? '' : base + '/dashboard', onUnauthorized, revision)
  const detail = useData<Detail>(id ? base + '/' + id : '', onUnauthorized, revision)
  const timeline = useData<Page<TimelineEntry>>(id ? base + '/' + id + '/timeline?after=' + historyAfter : '', onUnauthorized, revision)
  const evidence = useData<Page<Evidence>>(id ? base + '/' + id + '/evidence?after=' + evidenceAfter : '', onUnauthorized, revision)
  const capabilities = useData<{ canManage: boolean; responders: User[] }>(base + '/capabilities', onUnauthorized, revision)
  const services = useData<Service[]>(id || !capabilities.data?.canManage ? '' : '/api/scopes/' + scope.applicationEnvironmentId + '/services', onUnauthorized)
  const suffix = '?application=' + application.applicationId + '&scope=' + scope.applicationEnvironmentId
  const evidenceLink = '#telemetry' + suffix
  const link = (item: Item) => '#incidents/' + item.id + suffix
  useEffect(() => {
    if (timelineId && timeline.data) document.getElementById('timeline-' + timelineId)?.scrollIntoView({ block: 'center' })
  }, [timelineId, timeline.data])
  async function mutate<T>(url: string, data: object) {
    try { return await change<T>(session, url, 'POST', data) }
    catch (error) { if (error instanceof ApiError && error.status === 401) onUnauthorized(); throw error }
  }

  if (id) return <>
    <a className="registry-link" href={'#incidents' + suffix}>← Incident list</a>
    <Data result={detail}>{({ incident, description, version, canManage }) => {
      const next = incident.status === 0 ? 1 : incident.status === 1 ? 2 : incident.status === 3 ? 0 : null
      const perform = async (action: string, data: object) => {
        await mutate(base + '/' + id + '/' + action, { version, ...data })
        setRevision(value => value + 1)
      }
      return <section className="registry-panel">
        <h2>#{incident.id} {incident.title}</h2>
        <p>{application.displayName} · {scope.displayName} · {statuses[incident.status]} · {severities[incident.severity]}</p>
        <p>{incident.origin ? ruleNames[incident.rule ?? 0] : 'Manual'} · {incident.service ?? 'No related service'}</p>
        <p>Opened <time>{incident.openedUtc}</time> · Assigned to {incident.assignee ?? 'no one'}</p>
        {incident.resolvedUtc && <p>Resolved <time>{incident.resolvedUtc}</time></p>}
        {description && <p className="break-words whitespace-pre-wrap">{description}</p>}
        <button className="action-button" onClick={() => setRevision(value => value + 1)}>Refresh incident</button>
        {canManage && <div className="incident-actions">
          {next !== null && <Form label={next === 0 ? 'Reopen' : next === 1 ? 'Acknowledge' : 'Begin investigation'}
            confirm={next === 0 ? 'Reopen this incident?' : undefined} onSubmit={() => perform('transition', { status: next })} />}
          <Data result={capabilities}>{({ responders: users }) => <Form label="Assign" onSubmit={form =>
            perform('assign', { assignedUserId: Number(form.get('assignee')) || null })}>
            <label>Responder<select name="assignee" key={version} defaultValue={incident.assignedUserId ?? ''}>
              <option value="">Unassigned</option>{users.map(user => <option key={user.userId} value={user.userId}>{user.displayName} (#{user.userId})</option>)}
            </select></label>
          </Form>}</Data>
          <Form label="Add note" onSubmit={form => perform('note', { note: form.get('note') })}>
            <label>Investigation note<textarea name="note" required maxLength={1000} /></label>
          </Form>
          <Form label="Add comment" onSubmit={form => perform('comment', { note: form.get('comment') })}>
            <label>Comment<textarea name="comment" required maxLength={1000} /></label>
          </Form>
          {incident.status !== 3 && <Form label="Resolve" confirm="Resolve this incident?" onSubmit={form =>
            perform('transition', { status: 3, note: form.get('resolution') })}>
            <label>Resolution explanation<textarea name="resolution" required maxLength={1000} /></label>
          </Form>}
        </div>}
      </section>
    }}</Data>
    <section className="registry-panel"><h2>Timeline</h2>
      <Data result={timeline}>{data => data.items.length === 0 ? <p>No timeline entries.</p> :
        <ol className="registry-list">{data.items.map(item => <li key={item.id} id={'timeline-' + item.id} aria-current={String(item.id) === timelineId ? 'true' : undefined}>
          <strong>{item.kind}</strong> · {item.actor ?? 'System'} · <time>{item.occurredUtc}</time>
          {item.to !== null && <p>{item.from === null ? '' : statuses[item.from] + ' → '}{statuses[item.to]}</p>}
          {item.kind === 'Assignment' && <p>{item.assignee ?? 'Unassigned'}</p>}
          {item.note && <p className="whitespace-pre-wrap">{item.note}</p>}
        </li>)}</ol>}</Data>
      {timeline.data?.next && <button className="action-button" onClick={() => setHistoryAfter(timeline.data!.next!)}>Next timeline page</button>}
      {historyAfter > 0 && <button className="action-button" onClick={() => setHistoryAfter(0)}>First timeline page</button>}
    </section>
    <section className="registry-panel"><h2>Evidence</h2>
      <Data result={evidence}>{data => data.items.length === 0 ? <p>No evidence references.</p> :
        <ul className="registry-list">{data.items.map(item => <li key={item.id}>
          <p>{item.excerpt ?? 'Telemetry log'} · <time>{item.observedUtc}</time></p>
          {item.sourceScopeId === scope.applicationEnvironmentId && <>
            <a className="registry-link" href={evidenceLink + '&event=' + encodeURIComponent(item.sourceId) + '&observed=' + encodeURIComponent(item.observedUtc)}>Open log</a>
            {item.traceId && <> · <a className="registry-link" href={evidenceLink + '&trace=' + encodeURIComponent(item.traceId)
              + '&observed=' + encodeURIComponent(item.observedUtc)}>Open trace</a></>}
          </>}
        </li>)}</ul>}</Data>
      {evidence.data?.next && <button className="action-button" onClick={() => setEvidenceAfter(evidence.data!.next!)}>Next evidence page</button>}
      {evidenceAfter > 0 && <button className="action-button" onClick={() => setEvidenceAfter(0)}>First evidence page</button>}
    </section>
    {detail.data && (detail.data.canManage || !application.archivedUtc) && <>
      <IncidentKnowledge application={application.applicationId} scope={scope.applicationEnvironmentId}
        rule={detail.data.incident.rule} onUnauthorized={onUnauthorized} />
      <AnalysisPanel endpoint={base + '/' + id + '/analysis'} session={session} telemetryLink={evidenceLink}
        incidentLink={'#incidents/' + id + suffix} knowledgeScope={suffix} onUnauthorized={onUnauthorized} />
      <AnalysisPanel investigation endpoint={base + '/' + id + '/analysis'} session={session} telemetryLink={evidenceLink}
        incidentLink={'#incidents/' + id + suffix} knowledgeScope={suffix} onUnauthorized={onUnauthorized} />
    </>}
  </>

  return <>
    <section className="registry-panel"><h2>{application.displayName} · {scope.displayName}</h2>
      <button className="action-button" onClick={() => setRevision(value => value + 1)}>Refresh dashboard</button>
      <Data result={dashboard}>{data => <>
        <dl className="incident-metrics">
          <div><dt>Active</dt><dd>{data.incidents.status.filter(item => item.label !== 'Resolved').reduce((sum, item) => sum + item.count, 0)}</dd></div>
          {statuses.map(status => <div key={status}><dt>{status}</dt><dd>{data.incidents.status.find(item => item.label === status)?.count ?? 0}</dd></div>)}
        </dl>
        <p>{data.telemetryState} · observational signal</p>
        <p>Detection worker · {data.worker.state}{data.worker.lastError && ' · ' + data.worker.lastError}</p>
        {data.worker.lastSuccessUtc && <p>Last successful poll {data.worker.lastSuccessUtc} · {Math.round(data.worker.durationMs)} ms</p>}
        {data.worker.lastSuccessUtc && <p>Last poll · {data.worker.processed} processed · {data.worker.deduplicated} replayed
          {' '}· {data.worker.created} created · {data.worker.leaseContention} lease conflicts or skips</p>}
        <ul className="registry-list">{data.incidents.checkpoints.map(item => <li key={item.rule}>{ruleNames[item.rule]} · v{item.version}
          {' '}· processed through <time>{item.watermarkUtc}</time>{' '}· lag {Math.max(0, Math.round((Date.parse(data.asOfUtc)
            - Date.parse(item.watermarkUtc)) / 1000))}s</li>)}</ul>
        <div className="incident-metrics">
          <Buckets title="Active severity" data={data.incidents.severity} />
          <Buckets title="Affected services" data={data.incidents.services} />
          <Buckets title={data.exceptionTrendPartial ? 'Recent exceptions (partial sample)' : 'Recent exceptions'} data={data.exceptionTrend} />
        </div>
        <h3>Recently detected</h3>
        {data.incidents.recent.length ? <ul className="registry-list">{data.incidents.recent.map(item => <li key={item.id}>
          <a className="registry-link" href={link(item)}>#{item.id} {item.title}</a>
        </li>)}</ul> : <p>No detected incidents in this scope.</p>}
      </>}</Data>
    </section>
    {capabilities.error && <p role="alert">{capabilities.error}</p>}
    {capabilities.data?.canManage && !application.archivedUtc && <section className="registry-panel"><h2>Report an incident</h2>
      <Form label="Create incident" onSubmit={async form => {
        const sourceId = String(form.get('sourceId') ?? '').trim()
        const observedUtc = String(form.get('observedUtc') ?? '').trim()
        if (Boolean(sourceId) !== Boolean(observedUtc)) throw new ApiError(400, 'Enter both the source ID and its UTC timestamp.')
        const created = await mutate<{ id: number }>(base, { title: form.get('title'), description: form.get('description'),
          severity: Number(form.get('severity')), note: form.get('note'), serviceId: Number(form.get('service')) || null,
          evidence: sourceId ? [{ sourceId, observedUtc }] : [] })
        window.location.hash = 'incidents/' + created.id + suffix
      }}>
        <label>Title<input name="title" required maxLength={160} /></label>
        <label>Severity<select name="severity" defaultValue="1">{severities.map((severity, index) => <option key={severity} value={index}>{severity}</option>)}</select></label>
        <label>Related service<select name="service"><option value="">None</option>{services.data?.map(service =>
          <option key={service.serviceRegistrationId} value={service.serviceRegistrationId}>{service.name}</option>)}</select></label>
        <label>Description<textarea name="description" maxLength={2000} /></label>
        <label>Initial note<textarea name="note" maxLength={1000} /></label>
        <label>Evidence log ID<input name="sourceId" maxLength={100} /></label>
        <label>Evidence timestamp (UTC ISO 8601)<input name="observedUtc" maxLength={40} /></label>
      </Form>
    </section>}
    <section className="registry-panel"><h2>Incident list</h2>
      <form className="registry-form" onSubmit={event => {
        event.preventDefault()
        const values = new FormData(event.currentTarget)
        const params = new URLSearchParams()
        for (const [key, value] of values) {
          if (!value) continue
          const date = new Date(String(value))
          params.set(key, key === 'from' || key === 'to' ? date.toISOString() : String(value))
        }
        setPage(1); setFilter(params.toString())
      }}>
        <label>Search<input name="search" maxLength={120} /></label>
        <label>Status<select name="status"><option value="">All</option>{statuses.map(status => <option key={status}>{status}</option>)}</select></label>
        <label>Severity<select name="severity"><option value="">All</option>{severities.map(severity => <option key={severity}>{severity}</option>)}</select></label>
        <label>Origin<select name="origin"><option value="">All</option><option>Automatic</option><option>Manual</option></select></label>
        <label>Assigned user ID<input name="assignedUserId" type="number" min={1} /></label>
        <label>Opened since (local)<input name="from" type="datetime-local" /></label>
        <label>Opened before (local)<input name="to" type="datetime-local" /></label>
        <label>Sort<select name="sort"><option value="updated">Last updated</option><option value="opened">Opened</option><option value="severity">Severity</option></select></label>
        <button className="action-button">Apply filters</button>
      </form>
      <Data result={list}>{data => data.items.length === 0 ? <p>No matching incidents.</p> :
        <div className="incident-table"><table><thead><tr><th>Incident</th><th>Severity</th><th>Status</th><th>Origin</th><th>Assignee</th>
          <th>Opened</th><th>Updated</th></tr></thead><tbody>{data.items.map(item => <tr key={item.id}>
            <td><a className="registry-link" href={link(item)}>#{item.id} {item.title}</a></td>
            <td>{severities[item.severity]}</td><td>{statuses[item.status]}</td><td>{item.origin ? 'Automatic' : 'Manual'}</td>
            <td>{item.assignee ?? 'Unassigned'}</td><td>{item.openedUtc}</td><td>{item.updatedUtc}</td>
          </tr>)}</tbody></table></div>}</Data>
      <div className="registry-form">
        {page > 1 && <button className="action-button" onClick={() => setPage(page - 1)}>Previous page</button>}
        {list.data?.hasMore && page < 400 && <button className="action-button" onClick={() => setPage(page + 1)}>Next page</button>}
      </div>
    </section>
  </>
}

function Buckets({ title, data }: { title: string; data: Bucket[] }) {
  const max = Math.max(1, ...data.map(item => item.count))
  return <div><h3>{title}</h3>{data.length ? <ul>{data.map(item => <li key={item.label}>
    <span>{item.label} · {item.count}</span>
    <meter value={item.count} max={max} aria-label={item.label} />
  </li>)}</ul> : <p>No data.</p>}</div>
}
