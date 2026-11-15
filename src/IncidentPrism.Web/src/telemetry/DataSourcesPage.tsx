import { useState } from 'react'
import type { FormEvent } from 'react'
import { ApiError, change, errorMessage, request } from '../api/registry'
import type { Application, ApplicationDetails, Session } from '../api/registry'
import { useTelemetryData } from './useTelemetryData'

type Target = { profile: string; database: string; schema: string; table: string }
type Profile = { id: string; name: string; endpoint: string; databases: string[] }
type Table = { schema: string; name: string }
type Column = { name: string; type: string; nullable: boolean; increasingIdentity: boolean; unique: boolean }
type Mapping = { target: Target; identifier: string; timestamp: string; severity: string; event?: string;
  classification?: string; message?: string; levels: Record<string, number>; approvedEvents: Record<string, string> }
type Preview = { mapping: Mapping; latestId: number; page: { items: {
  logId: number; loggedOnDate: string | null; level: number; classification: string
}[] } }
type Settings = { enabled: boolean; timeZone: string | null; detectErrors: boolean; pollSeconds: number;
  batchSize: number; overlap: number; threshold: number; windowSeconds: number }
type Source = { id: number; scopeId: number; name: string; settings: Settings; status: string; lastError: string | null;
  baselineLogId: number | null; lastProcessedLogId: number | null; mapping: (Mapping & { endpoint: string }) | null }
type Service = { serviceRegistrationId: number; namespace: string; name: string; enabled: boolean }

const root = '/api/data-sources'
const labels = ['Unknown', 'Information', 'Error']
const fields = [
  ['pollSeconds', 'Poll interval (seconds)', 5, 3600, 30],
  ['batchSize', 'Batch size', 1, 250, 100],
  ['overlap', 'Replay overlap (IDs)', 0, 2000, 256],
  ['threshold', 'Error threshold', 1, 100, 3],
  ['windowSeconds', 'Error window (seconds)', 1, 900, 300],
] as const
const isText = (column: Column) => ['varchar', 'nvarchar', 'char', 'nchar', 'text', 'ntext'].includes(column.type)
const scopePath = (id: string | number) => '/api/scopes/' + id

export function DataSourcesPage({ session, onUnauthorized }: { session: Session; onUnauthorized: () => void }) {
  const [connector, setConnector] = useState('')
  const [profile, setProfile] = useState('')
  const [database, setDatabase] = useState('')
  const [accessible, setAccessible] = useState<string[]>()
  const [tested, setTested] = useState(false)
  const [search, setSearch] = useState('')
  const [target, setTarget] = useState<Target>()
  const [columns, setColumns] = useState<Column[]>()
  const [preview, setPreview] = useState<Preview>()
  const [app, setApp] = useState('')
  const [scope, setScope] = useState('')
  const [after, setAfter] = useState(0)
  const [revision, setRevision] = useState(0)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const profilePath = root + '/profiles/' + encodeURIComponent(profile)
  const profiles = useTelemetryData<Profile[]>(connector ? root + '/profiles' : '', onUnauthorized)
  const approved = profiles.data?.find(value => value.id === profile)
  const tables = useTelemetryData<Table[]>(tested ? profilePath + '/tables?' +
    new URLSearchParams({ database, search }) : '', onUnauthorized)
  const apps = useTelemetryData<Application[]>(preview ? '/api/applications' : '', onUnauthorized)
  const details = useTelemetryData<ApplicationDetails>(preview && app ? '/api/applications/' + app : '', onUnauthorized)
  const services = useTelemetryData<Service[]>(preview && scope ? scopePath(scope) + '/services' : '', onUnauthorized)
  const sources = useTelemetryData<Source[]>(root + '?after=' + after, onUnauthorized, revision)
  const loadError = profiles.error ?? tables.error ?? apps.error ?? details.error ?? services.error ?? sources.error

  function resetMapping() {
    setTarget(undefined)
    setColumns(undefined)
    setPreview(undefined)
  }

  async function run(operation: () => Promise<void>) {
    setError('')
    setNotice('')
    setBusy(true)
    try { await operation() }
    catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onUnauthorized()
      setError(failure instanceof ApiError ? errorMessage(failure) : failure instanceof Error ? failure.message : 'The operation failed.')
    } finally { setBusy(false) }
  }

  function inspect(value: string) {
    resetMapping()
    const table = value ? tables.data?.[Number(value)] : undefined
    if (!table) return
    const selected = { profile, database, schema: table.schema, table: table.name }
    void run(async () => {
      const metadata = await change<Column[]>(session, root + '/columns', 'POST', selected)
      setTarget(selected)
      setColumns(metadata)
    })
  }

  function previewRows(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!target) return
    const data = new FormData(event.currentTarget)
    const value = (key: string) => String(data.get(key) ?? '')
    void run(async () => {
      const pairs = [value('unknown'), value('information'), value('errors')].flatMap((text, level) =>
        text.split(',').map(item => item.trim()).filter(Boolean).map(item => [item, level] as const))
      if (new Set(pairs.map(([key]) => key.toUpperCase())).size !== pairs.length)
        throw new Error('Assign each source severity value only once.')
      if (pairs.length === 0) throw new Error('Enter at least one severity value.')
      const aliases = value('aliases').split('\n').map(line => line.trim()).filter(Boolean).map(line => {
        const split = line.indexOf('=')
        if (split <= 0) throw new Error('Enter each event alias as Source value=Display label.')
        return [line.slice(0, split).trim(), line.slice(split + 1).trim()]
      })
      const mapping = { target, identifier: value('identifier'), timestamp: value('timestamp'), severity: value('severity'),
        event: value('event') || undefined, classification: value('classification') || undefined, message: value('message') || undefined,
        levels: Object.fromEntries(pairs), approvedEvents: Object.fromEntries(aliases) }
      setPreview(await change<Preview>(session, root + '/preview', 'POST', mapping))
    })
  }

  function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!preview) return
    const data = new FormData(event.currentTarget)
    const settings = { enabled: false, timeZone: String(data.get('timeZone')).trim(), detectErrors: data.has('detectErrors'),
      ...Object.fromEntries(fields.map(([key]) => [key, Number(data.get(key))])) }
    void run(async () => {
      const source = await change<Source>(session, scopePath(scope) + '/sql-logs', 'POST', {
        serviceId: Number(data.get('service')), name: String(data.get('name')).trim(), mapping: preview.mapping, settings,
        initialLogId: data.get('initialLogId') === '' ? null : Number(data.get('initialLogId')),
      })
      setAfter(0)
      setRevision(value => value + 1)
      setNotice(source.name + (source.settings.enabled ? ' is already enabled.' : ' is saved. Enable monitoring below.'))
    })
  }

  return <>
    <h1>Data Sources</h1>
    <section className="registry-panel sql-source-wizard min-w-0 grid-cols-1">
      <h2>Register a source</h2>
      <fieldset className="registry-form min-w-0 border-0 p-0" disabled={busy}>
        <label>Connector type<select value={connector} onChange={event => {
          setConnector(event.target.value); setProfile(''); setDatabase(''); setTested(false); setAccessible(undefined); resetMapping()
        }}><option value="">Select a connector</option><option value="sql">SQL Server application logs</option></select></label>
        {connector && <label>Connection profile<select value={profile} onChange={event => {
          const next = event.target.value
          setProfile(next); setDatabase(profiles.data?.find(item => item.id === next)?.databases[0] ?? '')
          setTested(false); setAccessible(undefined); setSearch(''); resetMapping()
        }}><option value="">Select an approved profile</option>
          {profiles.data?.map(item => <option value={item.id} key={item.id}>{item.name} ({item.endpoint})</option>)}
        </select></label>}
        {approved && <>
          <label>Database<select value={database} onChange={event => {
            setDatabase(event.target.value); setTested(false); setSearch(''); resetMapping()
          }}>{(accessible ?? approved.databases).map(item => <option key={item}>{item}</option>)}</select></label>
          <button className="action-button" onClick={() => void run(async () => {
            await change(session, profilePath + '/test', 'POST', { database })
            setTested(true)
            setNotice('Connection test passed for ' + database + '.')
            setAccessible(await request<string[]>(profilePath + '/databases'))
          })}>Test connection</button>
        </>}
        {tested && <>
          <form className="registry-form" onSubmit={event => {
            event.preventDefault(); resetMapping(); setSearch(String(new FormData(event.currentTarget).get('tableSearch')).trim())
          }}>
            <label>Find a table<input name="tableSearch" maxLength={128} /></label>
            <button className="action-button">Find tables</button>
          </form>
          <label>Table<select disabled={!tables.data} value={target
            ? String(tables.data?.findIndex(item => item.schema === target.schema && item.name === target.table)) : ''}
          onChange={event => inspect(event.target.value)}>
            <option value="">Select a table</option>
            {tables.data?.map((item, index) => <option key={JSON.stringify(item)} value={index}>{item.schema}.{item.name}</option>)}
          </select></label>
          {tables.data?.length === 0 && <p>No readable tables matched.</p>}
        </>}
      </fieldset>
      {target && columns && <form key={JSON.stringify(target)} className="registry-form" onSubmit={previewRows}
        onChange={() => setPreview(undefined)}>
        <h3 className="basis-full">Column mapping</h3>
        <details className="basis-full"><summary>Column metadata</summary>
          <ul>{columns.map(column => <li key={column.name}>{column.name} · {column.type}
            {column.nullable ? ' · nullable' : ''}{column.increasingIdentity ? ' · increasing identity' : ''}
            {column.unique ? ' · unique key' : ''}</li>)}</ul>
        </details>
        <ColumnSelect name="identifier" label="Record identifier" columns={columns.filter(item =>
          item.type === 'int' && item.increasingIdentity && item.unique && !item.nullable)} required />
        <ColumnSelect name="timestamp" label="Timestamp column" columns={columns.filter(item =>
          ['datetime', 'smalldatetime', 'datetime2'].includes(item.type))} required />
        <ColumnSelect name="severity" label="Severity column" columns={columns.filter(isText)} required />
        <ColumnSelect name="event" label="Event column" columns={columns.filter(isText)} />
        <ColumnSelect name="classification" label="Classification column" columns={columns.filter(isText)} />
        <ColumnSelect name="message" label="Message column (content withheld)" columns={columns.filter(isText)} />
        <label>Information values<input name="information" maxLength={1600} defaultValue="Info" /></label>
        <label>Error values<input name="errors" maxLength={1600} defaultValue="Error" /></label>
        <label>Unknown values<input name="unknown" maxLength={1600} /></label>
        <p className="basis-full">Use commas between severity values. Unmapped values appear as Unknown.</p>
        <label>Approved event aliases<textarea name="aliases" rows={3} maxLength={4800}
          placeholder="Source value=Display label" /></label>
        <button className="action-button" disabled={busy}>Preview sanitized records</button>
      </form>}
      {preview && <>
        <h3>Sanitized preview</h3>
        <p>Greatest record ID {preview.latestId}. Monitoring starts after the greatest ID on the first successful poll or the specified initial checkpoint, whichever is higher.</p>
        {preview.page.items.length === 0 ? <p>The source is empty.</p> : <ul className="registry-list">{preview.page.items.map(row =>
          <li key={row.logId}>#{row.logId} · {row.loggedOnDate ?? 'Timestamp unavailable'} · {labels[row.level]} · {row.classification}</li>)}</ul>}
        <form className="registry-form" onSubmit={save}>
          <h3 className="basis-full">Scope and monitoring</h3>
          <label>Source name<input name="name" required maxLength={128} defaultValue={target?.table} /></label>
          <label>Application<select required value={app} onChange={event => { setApp(event.target.value); setScope('') }}>
            <option value="">Select an application</option>
            {apps.data?.filter(item => !item.archivedUtc).map(item =>
              <option key={item.applicationId} value={item.applicationId}>{item.displayName}</option>)}
          </select></label>
          <label>Environment<select required value={scope} disabled={!details.data} onChange={event => setScope(event.target.value)}>
            <option value="">Select an environment</option>
            {details.data?.scopes.map(item =>
              <option key={item.applicationEnvironmentId} value={item.applicationEnvironmentId}>{item.displayName}</option>)}
          </select></label>
          <label>Monitored service<select key={scope} name="service" required disabled={!services.data}>
            <option value="">Select an enabled service</option>
            {services.data?.filter(item => item.enabled).map(item => <option key={item.serviceRegistrationId} value={item.serviceRegistrationId}>
              {item.namespace}/{item.name}
            </option>)}
          </select></label>
          {scope && services.data?.every(item => !item.enabled) &&
            <p><a href={'#telemetry?application=' + app + '&scope=' + scope}>Register a monitored service in Telemetry</a></p>}
          <label>Source time zone<input name="timeZone" maxLength={128} required placeholder="UTC or Europe/Berlin" /></label>
          <label>Initial checkpoint<input name="initialLogId" type="number" min={0} max={2147483647} placeholder="Automatic" /></label>
          <label className="sql-source-check"><input name="detectErrors" type="checkbox" defaultChecked /> Detect application log errors</label>
          {fields.map(([key, label, min, max, defaultValue]) => <label key={key}>{label}
            <input name={key} type="number" min={min} max={max} defaultValue={defaultValue} required />
          </label>)}
          <button className="action-button" disabled={busy || !services.data?.some(item => item.enabled)}>Save source</button>
        </form>
      </>}
      {(error || loadError) && <p role="alert">{error || loadError}</p>}
      {notice && <p role="status">{notice}</p>}
    </section>
    <section className="registry-panel min-w-0 grid-cols-1">
      <h2>Registered sources</h2>
      <button className="action-button justify-self-start" disabled={busy} onClick={() => setRevision(value => value + 1)}>Refresh sources</button>
      {sources.data?.length === 0 && <p>No sources on this page.</p>}
      <ul className="registry-list">{sources.data?.map(source => <li key={source.id}>
        <strong>{source.name}</strong> · {source.status} · scope {source.scopeId} · checkpoint {source.lastProcessedLogId ?? 'pending'}
        <div>{source.mapping ? [source.mapping.endpoint, source.mapping.target.database, source.mapping.target.schema,
          source.mapping.target.table].join(' / ') : 'Legacy SL_New.dbo.Logs'}</div>
        {source.lastError && <div>{source.lastError}</div>}
        <button className="action-button" disabled={busy} onClick={() => void run(async () => {
          const enabled = !source.settings.enabled
          await change(session, scopePath(source.scopeId) + '/sql-logs/' + source.id, 'PUT', { ...source.settings, enabled })
          setRevision(value => value + 1)
          setNotice(source.name + (enabled ? ' monitoring enabled.' : ' monitoring disabled.'))
        })}>{source.settings.enabled ? 'Disable monitoring' : 'Enable monitoring'}</button>
      </li>)}</ul>
      {after > 0 && <button className="action-button" onClick={() => setAfter(0)}>First sources</button>}
      {sources.data?.length === 25 && <button className="action-button" onClick={() => setAfter(sources.data!.at(-1)!.id)}>Next sources</button>}
    </section>
  </>
}

function ColumnSelect({ name, label, columns, required = false }: {
  name: string; label: string; columns: Column[]; required?: boolean
}) {
  return <label>{label}<select name={name} required={required}><option value="">{required ? 'Select a column' : 'None'}</option>
    {columns.map(column => <option key={column.name} value={column.name}>{column.name} ({column.type})</option>)}
  </select></label>
}
