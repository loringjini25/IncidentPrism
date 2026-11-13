import { useEffect, useState } from 'react'
import type { FormEvent, ReactNode } from 'react'
import { ApiError, change, errorMessage, request } from '../api/registry'
import type { Application, ApplicationDetails, Environment, Grant, Scope, Session, User } from '../api/registry'

type Result<T> = { data: T | null; error: string }

function useResource<T>(url: string, version: number, onUnauthorized: () => void) {
  const [result, setResult] = useState<{ key: string; result: Result<T> } | null>(null)
  const key = url + ':' + version

  useEffect(() => {
    if (!url) return
    const controller = new AbortController()
    request<T>(url, { signal: controller.signal }).then(
      data => { if (!controller.signal.aborted) setResult({ key, result: { data, error: '' } }) },
      error => {
        if (controller.signal.aborted) return
        if (error instanceof ApiError && error.status === 401) onUnauthorized()
        setResult({ key, result: { data: null, error: errorMessage(error) } })
      },
    )
    return () => controller.abort()
  }, [key, url, onUnauthorized])

  return result?.key === key ? result.result : { data: null, error: '' }
}

function Data<T>({ result, children }: { result: Result<T>; children: (data: T) => ReactNode }) {
  if (result.error) return <p role="alert">{result.error}</p>
  if (result.data === null) return <p role="status">Loading…</p>
  return children(result.data)
}

type Mutate = <T>(url: string, method: string, body?: object) => Promise<T>

function NameForm({ initialName = '', identifier, submitLabel, onSubmit }: {
  initialName?: string
  identifier?: string
  submitLabel: string
  onSubmit: (name: string, key: string) => Promise<unknown>
}) {
  return <RegistryForm submitLabel={submitLabel} onSubmit={form =>
    onSubmit(String(form.get('displayName')), String(form.get('identifier') ?? ''))}>
    {identifier && <label>{identifier}<input name="identifier" maxLength={64} required /></label>}
    <label>Display name<input name="displayName" defaultValue={initialName} maxLength={200} required /></label>
  </RegistryForm>
}

function RegistryForm({ children, submitLabel, onSubmit, confirmMessage }: {
  children?: ReactNode; submitLabel: string; onSubmit: (form: FormData) => Promise<unknown>
  confirmMessage?: string
}) {
  const [busy, setBusy] = useState(false)
  const [feedback, setFeedback] = useState<{ error: boolean; message: string } | null>(null)
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (confirmMessage && !window.confirm(confirmMessage)) return
    const form = new FormData(event.currentTarget)
    setBusy(true)
    setFeedback(null)
    try {
      await onSubmit(form)
      setFeedback({ error: false, message: 'Saved.' })
    } catch (error) {
      setFeedback({ error: true, message: errorMessage(error) })
    } finally {
      setBusy(false)
    }
  }
  return <form className="registry-form" onSubmit={submit}>
    {children}
    <button className="action-button" disabled={busy}>{busy ? 'Saving…' : submitLabel}</button>
    {feedback && <span role={feedback.error ? 'alert' : 'status'}>{feedback.message}</span>}
  </form>
}

function Grants({ scope, users, mutate, version, onUnauthorized }: {
  scope: Scope; users: User[]; mutate: Mutate; version: number; onUnauthorized: () => void
}) {
  const url = `/api/scopes/${scope.applicationEnvironmentId}/grants`
  const grants = useResource<Grant[]>(url, version, onUnauthorized)
  return <div className="registry-grants">
    <h3>Access for {scope.displayName}</h3>
    <Data result={grants}>{items => items.length === 0 ? <p>No grants.</p> : <ul>
      {items.map(grant => <li key={`${grant.userId}:${grant.roleId}`}>
        <span>{grant.displayName} (#{grant.userId}) · {grant.roleId === 2 ? 'Viewer' : 'Responder'}</span>
        <RegistryForm submitLabel="Revoke" onSubmit={() => mutate(`${url}/${grant.userId}/${grant.roleId}`, 'DELETE')} />
      </li>)}
    </ul>}</Data>
    {users.length > 0 && <RegistryForm submitLabel="Grant access" onSubmit={form =>
      mutate(url, 'POST', { userId: Number(form.get('userId')), roleId: Number(form.get('roleId')) })}>
      <label>User<select name="userId" required defaultValue="">
        <option value="" disabled>Select a user</option>
        {users.map(user => <option value={user.userId} key={user.userId}>{user.displayName} (#{user.userId})</option>)}
      </select></label>
      <label>Role<select name="roleId"><option value="2">Viewer</option><option value="3">Responder</option></select></label>
    </RegistryForm>}
  </div>
}

export function RegistryPage({ session, page, onUnauthorized }: {
  session: Session; page: string; onUnauthorized: () => void
}) {
  const [version, setVersion] = useState(0)
  const appUrl = page.startsWith('applications/') ? '/api/' + page : ''
  const apps = useResource<Application[]>(page === 'applications' ? '/api/applications' : '', version, onUnauthorized)
  const details = useResource<ApplicationDetails>(appUrl, version, onUnauthorized)
  const environments = useResource<Environment[]>(page === 'environments' || (appUrl && session.isAdmin) ? '/api/environments' : '', version, onUnauthorized)
  const users = useResource<User[]>(appUrl && session.isAdmin ? '/api/access/users' : '', version, onUnauthorized)

  const mutate: Mutate = async <T,>(url: string, method: string, body?: object) => {
    try {
      const result = await change<T>(session, url, method, body)
      setVersion(current => current + 1)
      return result
    } catch (error) {
      if (error instanceof ApiError && error.status === 401) onUnauthorized()
      throw error
    }
  }

  if (appUrl) return <>
    <a className="registry-link" href="#applications">← Applications</a>
    <Data result={details}>{({ application, scopes }) => <>
      <h1>{application.displayName}</h1>
      <p>{application.slug}{application.archivedUtc && ' · Archived'}</p>
      {session.isAdmin && !application.archivedUtc && <section className="registry-panel">
        <h2>Application settings</h2>
        <NameForm initialName={application.displayName} submitLabel="Save name"
          onSubmit={displayName => mutate(appUrl, 'PUT', { displayName })} />
        <RegistryForm submitLabel="Archive application"
          confirmMessage="Archive this application? Scoped users will lose access."
          onSubmit={() => mutate(appUrl + '/archive', 'POST')} />
      </section>}
      <section className="registry-panel">
        <h2>Environments</h2>
        {scopes.length === 0 ? <p>No accessible environments.</p> : <ul className="registry-list">
          {scopes.map(scope => <li key={scope.applicationEnvironmentId}>{scope.displayName} · {scope.code}
            {' '}<a className="registry-link" href={`#telemetry?application=${application.applicationId}&scope=${scope.applicationEnvironmentId}`}>Telemetry</a>
          </li>)}
        </ul>}
        {session.isAdmin && !application.archivedUtc && <Data result={environments}>{items => {
          const available = items.filter(environment => !scopes.some(scope => scope.environmentId === environment.environmentId))
          return available.length > 0 && <RegistryForm submitLabel="Associate environment"
            onSubmit={form => mutate(appUrl + '/environments', 'POST', { environmentId: Number(form.get('environmentId')) })}>
            <label>Environment<select name="environmentId" defaultValue="" required>
              <option value="" disabled>Select an environment</option>
              {available.map(environment => <option key={environment.environmentId} value={environment.environmentId}>{environment.displayName}</option>)}
            </select></label>
          </RegistryForm>
        }}</Data>}
      </section>
      {session.isAdmin && scopes.length > 0 && <section className="registry-panel">
        <h2>Access grants</h2>
        <Data result={users}>{items => scopes.map(scope =>
          <Grants key={scope.applicationEnvironmentId} scope={scope} users={application.archivedUtc ? [] : items}
            mutate={mutate} version={version} onUnauthorized={onUnauthorized} />)}</Data>
      </section>}
    </>}</Data>
  </>

  if (page === 'environments') return <>
    <h1>Environments</h1>
    {session.isAdmin && <section className="registry-panel"><h2>Create environment</h2>
      <NameForm identifier="Environment code" submitLabel="Create environment"
        onSubmit={(displayName, code) => mutate('/api/environments', 'POST', { displayName, code })} />
    </section>}
    <section className="registry-panel"><h2>Available environments</h2>
      <Data result={environments}>{items => items.length === 0 ? <p>No accessible environments.</p> :
        <ul className="registry-list">{items.map(environment => <li key={environment.environmentId}>
          <strong>{environment.displayName}</strong> · {environment.code}
          {session.isAdmin && <details><summary>Edit environment</summary>
            <NameForm initialName={environment.displayName} submitLabel="Save name"
              onSubmit={displayName => mutate(`/api/environments/${environment.environmentId}`, 'PUT', { displayName })} />
          </details>}
        </li>)}</ul>}</Data>
    </section>
  </>

  return <>
    <h1>Applications</h1>
    {session.isAdmin && <section className="registry-panel"><h2>Register application</h2>
      <NameForm identifier="Application slug" submitLabel="Register application" onSubmit={async (displayName, slug) => {
        const created = await mutate<Application>('/api/applications', 'POST', { displayName, slug })
        window.location.hash = `applications/${created.applicationId}`
      }} />
    </section>}
    <section className="registry-panel"><h2>Registered applications</h2>
      <Data result={apps}>{items => items.length === 0 ? <p>No accessible applications.</p> :
        <ul className="registry-list">{items.map(application => <li key={application.applicationId}>
          <a className="registry-link" href={`#applications/${application.applicationId}`}>{application.displayName}</a>
          <span> · {application.slug}{application.archivedUtc && ' · Archived'}</span>
        </li>)}</ul>}</Data>
    </section>
  </>
}
