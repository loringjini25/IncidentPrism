import { useState } from 'react'
import type { FormEvent } from 'react'
import { ApiError, change, errorMessage } from '../api/registry'
import type { Session } from '../api/registry'
import { useTelemetryData } from './useTelemetryData'

type Settings = { enabled: boolean; timeZone: string | null; pollSeconds: number; batchSize: number; overlap: number;
  detectErrors: boolean; threshold: number; windowSeconds: number }
type Source = { id: number; serviceId: number; name: string; settings: Settings; baselineLogId: number | null;
  lastProcessedLogId: number | null; lastAttemptUtc: string | null; lastSuccessUtc: string | null;
  lastError: string | null; status: string; detectedIncidents: number; pendingExports: number }
type Row = { logId: number; loggedOnDate: string | null; level: number; classification: string }
type Page = { items: Row[]; nextCursor: string | null }
type Dashboard = { totals: { total: number; information: number; errors: number; unknown: number;
  lastLogId: number | null; lastLoggedOnDate: string | null; days: { date: string; total: number; errors: number }[] };
  recent: Row[] }
type Backfill = { matching: number; duplicates: number; imported: number; skipped: number }
type Service = { serviceRegistrationId: number; namespace: string; name: string; enabled: boolean }

const initial: Settings = { enabled: false, timeZone: null, pollSeconds: 30, batchSize: 100, overlap: 256,
  detectErrors: true, threshold: 3, windowSeconds: 300 }
const levels = ['Unknown', 'Information', 'Error']

function localTime(value: string | null) { return value?.replace('T', ' ') ?? 'Unavailable' }

export function SqlLogsPanel({ scope, session, services, onUnauthorized, logReference }: {
  scope: number; session: Session; services: Service[]; onUnauthorized: () => void; logReference?: string
}) {
  const link = /^sql-log-([1-9]\d*)-([1-9]\d*)$/.exec(logReference ?? '')
  const base = '/api/scopes/' + scope + '/sql-logs'
  const [revision, setRevision] = useState(0)
  const [selected, setSelected] = useState(link?.[1] ?? '')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const sources = useTelemetryData<Source[]>(base, onUnauthorized, revision)
  const current = selected ? sources.data?.find(source => String(source.id) === selected) : sources.data?.[0]

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const data = new FormData(event.currentTarget)
    const settings: Settings = {
      enabled: data.has('enabled'), detectErrors: data.has('detectErrors'), timeZone: String(data.get('timeZone')).trim() || null,
      pollSeconds: Number(data.get('pollSeconds')), batchSize: Number(data.get('batchSize')), overlap: Number(data.get('overlap')),
      threshold: Number(data.get('threshold')), windowSeconds: Number(data.get('windowSeconds')),
    }
    setError('')
    setBusy(true)
    try {
      const saved = await change<Source>(session, current ? base + '/' + current.id : base, current ? 'PUT' : 'POST',
        current ? settings : { serviceId: Number(data.get('serviceId')), settings })
      setSelected(String(saved.id))
      setRevision(value => value + 1)
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onUnauthorized()
      setError(errorMessage(failure))
    } finally { setBusy(false) }
  }

  return <>
    <section className="registry-panel">
      <h2>External Log Sources</h2>
      {sources.error && <p role="alert">{sources.error}</p>}
      {!sources.data && !sources.error && <p role="status">Loading SQL log sources…</p>}
      {sources.data?.length === 0 && <p>No SQL source is registered for this scope.</p>}
      {sources.data && sources.data.length > 0 && <label>SQL source<select value={selected || String(sources.data[0].id)}
        onChange={event => setSelected(event.target.value)}>
        {selected && !current && <option value={selected}>Unavailable source</option>}
        {sources.data.map(source => <option key={source.id} value={source.id}>{source.name}</option>)}
      </select></label>}
      {sources.data && selected && !current && <p role="alert">This SQL log source is unavailable in the selected scope.</p>}
      {current && <p>{current.status} · source clock {current.settings.timeZone ?? 'unconfirmed'}</p>}
      {session.isAdmin && sources.data && (!selected || current) &&
        <details open={!current}><summary>{current ? 'Configure monitoring' : 'Register SL_New Application Logs'}</summary>
          <form key={current ? current.id + ':' + revision : 'new'} className="registry-form" onSubmit={save}>
            {!current && <label>Monitored service<select name="serviceId" required>
              <option value="">Select an enabled service in this scope</option>
              {services.filter(item => item.enabled).map(item => <option key={item.serviceRegistrationId} value={item.serviceRegistrationId}>
                {item.namespace}/{item.name}
              </option>)}
            </select></label>}
            <label>Source time zone<input name="timeZone" maxLength={128} defaultValue={current?.settings.timeZone ?? ''}
              placeholder="Leave blank until confirmed" /></label>
            <label><input type="checkbox" name="enabled" defaultChecked={current?.settings.enabled ?? initial.enabled} /> Enable monitoring</label>
            <label><input type="checkbox" name="detectErrors" defaultChecked={current?.settings.detectErrors ?? initial.detectErrors} /> Detect application log errors</label>
            {([
              ['pollSeconds', 'Poll interval (seconds)', 5, 3600], ['batchSize', 'Batch size', 1, 250],
              ['overlap', 'Replay overlap (IDs)', 0, 2000], ['threshold', 'Error threshold', 1, 100], ['windowSeconds', 'Error window (seconds)', 1, 900],
            ] as const).map(([key, label, min, max]) => <label key={key}>{label}
              <input name={key} type="number" min={min} max={max} required defaultValue={current?.settings[key] ?? initial[key]} />
            </label>)}
            <button className="action-button" disabled={busy || (!current && services.every(service => !service.enabled))}>
              {current ? 'Save monitoring settings' : 'Register source'}
            </button>
          </form>
        </details>}
      {error && <p role="alert">{error}</p>}
    </section>
    {current && <Logs key={current.id} source={current} endpoint={base + '/' + current.id} session={session}
      onUnauthorized={onUnauthorized} revision={revision} logId={link?.[1] === String(current.id) ? link[2] : undefined}
      refresh={() => setRevision(value => value + 1)} />}
  </>
}

function Logs({ source, endpoint, session, onUnauthorized, revision, refresh, logId }: {
  source: Source; endpoint: string; session: Session; onUnauthorized: () => void; revision: number; refresh: () => void; logId?: string
}) {
  const [filters, setFilters] = useState('')
  const [cursor, setCursor] = useState('')
  const [pageRevision, setPageRevision] = useState(0)
  const [detail, setDetail] = useState(logId ?? '')
  const [backfill, setBackfill] = useState<Backfill>()
  const [backfillError, setBackfillError] = useState('')
  const [backfillBusy, setBackfillBusy] = useState(false)
  const dashboard = useTelemetryData<Dashboard>(endpoint, onUnauthorized, revision)
  const page = useTelemetryData<Page>(endpoint + '/logs?limit=30' + filters + (cursor ? '&cursor=' + encodeURIComponent(cursor) : ''),
    onUnauthorized, pageRevision)
  const selected = useTelemetryData<Row>(detail ? endpoint + '/logs/' + detail : '', onUnauthorized, revision)
  const totals = dashboard.data?.totals

  function search(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const parameters = new URLSearchParams()
    new FormData(event.currentTarget).forEach((value, name) => {
      if (String(value).trim()) parameters.set(name, String(value).trim())
    })
    setFilters(parameters.size ? '&' + parameters : '')
    setCursor('')
    setPageRevision(value => value + 1)
  }

  async function runBackfill(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const data = new FormData(event.currentTarget)
    const submitter = (event.nativeEvent as SubmitEvent).submitter as HTMLButtonElement | null
    setBackfillError('')
    setBackfill(undefined)
    setBackfillBusy(true)
    try {
      setBackfill(await change<Backfill>(session, endpoint + '/backfill', 'POST', {
        fromId: Number(data.get('fromId')), toId: Number(data.get('toId')), import: submitter?.value === 'import',
      }))
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onUnauthorized()
      setBackfillError(errorMessage(failure))
    } finally { setBackfillBusy(false) }
  }

  return <>
    <section className="registry-panel">
      <h2>SQL log monitoring</h2>
      <button className="action-button" onClick={refresh}>Refresh source</button>
      <dl className="incident-metrics">
        <Metric label="Connector">{source.status}</Metric>
        <Metric label="Last attempted poll">{source.lastAttemptUtc ?? 'None'}</Metric>
        <Metric label="Last successful poll">{source.lastSuccessUtc ?? 'None'}</Metric>
        <Metric label="Initial / current LogId">{source.baselineLogId ?? '—'} / {source.lastProcessedLogId ?? '—'}</Metric>
        <Metric label="Detected incidents">{source.detectedIncidents}</Metric>
        <Metric label="Pending Collector sends">{source.pendingExports}</Metric>
      </dl>
      {source.lastError && <p role="alert">{source.lastError}</p>}
      {dashboard.error && <p role="alert">{dashboard.error}</p>}
      {!dashboard.data && !dashboard.error && <p role="status">Loading source totals…</p>}
      {totals && <>
        <h3>Historical counts</h3>
        <dl className="incident-metrics">
          <Metric label="Total logs">{totals.total}</Metric><Metric label="Information">{totals.information}</Metric>
          <Metric label="Errors">{totals.errors}</Metric><Metric label="Unclassified">{totals.unknown}</Metric>
          <Metric label="Error percentage">{totals.total ? (100 * totals.errors / totals.total).toFixed(1) : '0'}%</Metric>
          <Metric label="Greatest observed LogId">{totals.lastLogId ?? 'None'}</Metric>
        </dl>
        <p>Latest source timestamp {localTime(totals.lastLoggedOnDate)}. Counts cover source history.</p>
        <h3>Recent source records</h3>
        {dashboard.data?.recent.length ? <LogRows rows={dashboard.data.recent} select={setDetail} /> : <p>No source activity has been recorded.</p>}
        <details><summary>Daily log and error trend</summary>
          <table><thead><tr><th>Source date</th><th>Logs</th><th>Errors</th></tr></thead><tbody>
            {totals.days.map(item => <tr key={item.date}><td>{item.date.slice(0, 10)}</td><td>{item.total}</td><td>{item.errors}</td></tr>)}
          </tbody></table>
        </details>
      </>}
    </section>
    {detail && <section className="registry-panel">
      <h2>SQL Log #{detail}</h2>
      {selected.error && <p role="alert">{selected.error}</p>}
      {!selected.data && !selected.error && <p role="status">Loading source record…</p>}
      {selected.data && <LogRows rows={[selected.data]} />}
      <button className="action-button" onClick={() => setDetail('')}>Close record</button>
    </section>}
    <section className="registry-panel">
      <h2>Historical SQL logs</h2>
      <form className="registry-form" onSubmit={search}>
        <label>From (source time)<input type="datetime-local" name="from" /></label>
        <label>Before (source time)<input type="datetime-local" name="to" /></label>
        <label>Severity<select name="level" aria-label="Severity"><option value="">All</option>
          {levels.map((level, index) => <option key={level} value={index}>{level}</option>)}
        </select></label>
        <label>Event classification<input name="eventName" maxLength={80} /></label>
        <label>Search safe fields<input name="text" maxLength={80} /></label>
        <label>Sort by<select name="order"><option value="Timestamp">Timestamp, latest first</option>
          <option value="Identifier">LogId, highest first</option></select></label>
        <button className="action-button">Search SQL logs</button>
      </form>
      {page.error && <p role="alert">{page.error}</p>}
      {!page.data && !page.error && <p role="status">Loading SQL log records…</p>}
      {page.data?.items.length === 0 && <p>No source records matched the filters.</p>}
      {page.data && page.data.items.length > 0 && <LogRows rows={page.data.items} select={setDetail} />}
      {page.data?.nextCursor && <button className="action-button" onClick={() => setCursor(page.data?.nextCursor ?? '')}>Next SQL log page</button>}
      {cursor && <button className="action-button" onClick={() => setCursor('')}>First SQL log page</button>}
    </section>
    {session.isAdmin && <section className="registry-panel">
      <h2>Historical backfill</h2>
      <p>Import stores sanitized records in OpsPilot for audit. It creates no incidents or telemetry exports.</p>
      <form className="registry-form" onSubmit={runBackfill}>
        <label>First LogId<input type="number" name="fromId" min={1} required /></label>
        <label>Last LogId<input type="number" name="toId" min={1} required /></label>
        <button className="action-button" disabled={backfillBusy}>Preview</button>
        <button className="action-button" value="import" disabled={backfillBusy}>Import historical records</button>
      </form>
      {backfillError && <p role="alert">{backfillError}</p>}
      {backfill && <p role="status">{backfill.matching} matching · {backfill.duplicates} duplicates · {backfill.imported} imported · {backfill.skipped} skipped</p>}
    </section>}
  </>
}

function Metric({ label, children }: { label: string; children: React.ReactNode }) {
  return <div><dt>{label}</dt><dd>{children}</dd></div>
}

function LogRows({ rows, select }: { rows: Row[]; select?: (id: string) => void }) {
  return <ul className="registry-list">
    {rows.map(row => <li key={row.logId}>
      <strong data-severity={levels[row.level]}>{levels[row.level]}</strong> · {localTime(row.loggedOnDate)} · {row.classification} ·
      {select ? <button className="action-button telemetry-inline" onClick={() => select(String(row.logId))}>Open Log #{row.logId}</button> :
        ' Log #' + row.logId}
    </li>)}
  </ul>
}
