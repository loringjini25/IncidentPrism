import { useEffect, useState } from 'react'
import type { FormEvent, ReactNode } from 'react'
import { ApiError, change, errorMessage, request } from '../api/registry'
import type { Application, ApplicationDetails, Session } from '../api/registry'

type Item = { id: number; title: string; type: number; state: number; currentVersion: number | null; updatedUtc: string; version: string }
type Version = { id: number; number: number; state: number; hash: string; publishedUtc: string | null; retiredUtc: string | null; approvedBy: number | null }
type Section = { id: number; heading: string; content: string }
type Detail = { document: Item; source: string; incidentId: number | null; selected: Version; versions: Version[]; markdown: string; sections: Section[] }
type Hit = { documentId: number; versionId: number; version: number; chunkId: number; title: string; heading: string; excerpt: string; score: number; type: number }
type Load<T> = { key: string; data?: T; error?: string }
const types = ['Runbook', 'Historical incident']
const states = ['Draft', 'Published', 'Retired']

function useRead<T>(url: string, onUnauthorized: () => void, revision = 0): Load<T> {
  const key = url + ':' + revision
  const [state, setState] = useState<Load<T>>()
  useEffect(() => {
    if (!url) return
    const abort = new AbortController()
    request<T>(url, { signal: AbortSignal.any([abort.signal, AbortSignal.timeout(12000)]) }).then(
      data => { if (!abort.signal.aborted) setState({ key, data }) },
      failure => {
        if (abort.signal.aborted) return
        if (failure instanceof ApiError && failure.status === 401) onUnauthorized()
        setState({ key, error: errorMessage(failure) })
      },
    )
    return () => abort.abort()
  }, [url, key, onUnauthorized])
  return state?.key === key ? state : { key }
}

function Loaded<T>({ value, children }: { value: Load<T>; children: (value: T) => ReactNode }) {
  return value.error ? <p role="alert">{value.error}</p> : value.data === undefined ? <p role="status">Loading…</p> : children(value.data)
}

function Form({ label, children, save }: { label: string; children?: ReactNode; save: (data: FormData) => Promise<unknown> }) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setBusy(true)
    setError('')
    try { await save(new FormData(event.currentTarget)) }
    catch (failure) { setError(errorMessage(failure)) }
    finally { setBusy(false) }
  }
  return <form className="registry-form knowledge-form" onSubmit={submit}>{children}
    <button className="action-button" disabled={busy}>{busy ? 'Saving…' : label}</button>
    {error && <p role="alert">{error}</p>}
  </form>
}

function Markdown({ text }: { text: string }) {
  // Render a small Markdown subset as React text nodes. Links and HTML are intentionally displayed literally.
  const blocks = text.split(/^\s*(?:```|~~~)[^\n]*$/m)
  return <div className="knowledge-markdown">{blocks.map((block, blockIndex) =>
    blockIndex % 2 ? <pre key={blockIndex}><code>{block.trim()}</code></pre> :
      <div key={blockIndex}>{block.split('\n').map((line, index) => {
        const heading = /^#{1,6}\s+(.+)$/.exec(line)
        if (heading) return <h4 key={index}>{heading[1]}</h4>
        if (!line.trim()) return null
        return <p key={index}>{line.replace(/^\s*[-*]\s+/, '• ')}</p>
      })}</div>
  )}</div>
}

function knowledgeHref(application: number | string, scope: number | string, document: number, version?: number, chunk?: number) {
  return '#knowledge/' + document + '?application=' + application + '&scope=' + scope +
    (version ? '&version=' + version : '') + (chunk ? '&chunk=' + chunk : '')
}

export function KnowledgePage({ page, session, onUnauthorized }: { page: string; session: Session; onUnauthorized: () => void }) {
  const params = new URLSearchParams(page.split('?')[1])
  const [app, setApp] = useState(params.get('application') ?? '')
  const [scope, setScope] = useState(params.get('scope') ?? '')
  const apps = useRead<Application[]>('/api/applications', onUnauthorized)
  const application = useRead<ApplicationDetails>(app ? '/api/applications/' + app : '', onUnauthorized)
  const valid = application.data?.scopes.some(item => String(item.applicationEnvironmentId) === scope)
  const document = /^knowledge\/(\d+)/.exec(page)?.[1]
  return <>
    <h1>Knowledge</h1>
    <section className="registry-panel">
      <div className="registry-form">
        <label>Application<select value={app} onChange={event => {
          setApp(event.target.value); setScope('')
          if (document) window.location.hash = 'knowledge?application=' + event.target.value
        }}><option value="">Choose application</option>
          {apps.data?.map(item => <option key={item.applicationId} value={item.applicationId}>{item.displayName}</option>)}</select></label>
        <label>Environment<select value={scope} disabled={!application.data} onChange={event => {
          setScope(event.target.value)
          if (document) window.location.hash = 'knowledge?application=' + app + '&scope=' + event.target.value
        }}><option value="">Choose environment</option>
          {application.data?.scopes.map(item => <option key={item.applicationEnvironmentId} value={item.applicationEnvironmentId}>{item.displayName}</option>)}</select></label>
      </div>
      {(apps.error || application.error) && <p role="alert">{apps.error ?? application.error}</p>}
      {scope && application.data && !valid && <p role="alert">This environment is unavailable or access was revoked.</p>}
    </section>
    {valid && <KnowledgeScope key={scope} app={app} scope={scope} document={document} version={params.get('version')}
      chunk={params.get('chunk')} session={session} onUnauthorized={onUnauthorized} />}
  </>
}

function KnowledgeScope({ app, scope, document, version, chunk, session, onUnauthorized }: {
  app: string; scope: string; document?: string; version: string | null; chunk: string | null; session: Session; onUnauthorized: () => void
}) {
  const base = '/api/scopes/' + scope + '/knowledge'
  const back = '#knowledge?application=' + app + '&scope=' + scope
  const [revision, setRevision] = useState(0)
  const [page, setPage] = useState(1)
  const [filter, setFilter] = useState('')
  const [search, setSearch] = useState('')
  const [markdown, setMarkdown] = useState('')
  const list = useRead<{ items: Item[]; hasMore: boolean }>(document ? '' : base + '?page=' + page + filter, onUnauthorized, revision)
  const detail = useRead<Detail>(document ? base + '/' + document + (version ? '?version=' + encodeURIComponent(version) : '') : '', onUnauthorized, revision)
  const hits = useRead<Hit[]>(search ? base + '/search?' + search : '', onUnauthorized, revision)
  useEffect(() => {
    if (chunk && detail.data) window.document.getElementById('knowledge-' + chunk)?.scrollIntoView({ block: 'center' })
  }, [chunk, detail.data])
  const refresh = () => setRevision(value => value + 1)
  async function mutate<T>(path: string, method: string, input: object) {
    try { return await change<T>(session, path, method, input) }
    catch (failure) { if (failure instanceof ApiError && failure.status === 401) onUnauthorized(); throw failure }
  }

  if (document) return <>
    <a href={back} className="registry-link">← Knowledge list</a>
    <Loaded value={detail}>{data => <section className="registry-panel">
      <h2>{data.document.title}</h2>
      <p>{types[data.document.type]} · Version {data.selected.number} · {states[data.selected.state]}</p>
      <p>Source {data.source}{data.selected.publishedUtc && ' · Published ' + new Date(data.selected.publishedUtc).toLocaleString()}</p>
      <p className="break-all">SHA-256 {data.selected.hash}</p>
      {data.incidentId && <a className="registry-link" href={'#incidents/' + data.incidentId + '?application=' + app + '&scope=' + scope}>Source incident</a>}
      <h3>Version history</h3>
      <ul className="registry-list">{data.versions.map(item => <li key={item.id}>
        <a className="registry-link" href={knowledgeHref(app, scope, data.document.id, item.id)}>Version {item.number} · {states[item.state]}</a>
      </li>)}</ul>
      {data.sections.length ? <>
        <h3>Sections</h3>
        <ul className="registry-list">{data.sections.map(item => <li key={item.id}><a className="registry-link"
          href={knowledgeHref(app, scope, data.document.id, data.selected.id, item.id)}>{item.heading}</a></li>)}</ul>
        {data.sections.map(item => <div key={item.id} id={'knowledge-' + item.id} className="knowledge-section" aria-current={String(item.id) === chunk ? 'true' : undefined}>
          <h3>{item.heading}</h3><Markdown text={item.content} />
        </div>)}
      </> : <Markdown text={data.markdown} />}
      {session.isAdmin && <>
        <DraftEditor key={data.document.version} data={data} save={async value => {
          const saved = await mutate<{ id: number }>(base + '/' + document + '/draft', 'PUT', { markdown: value, version: data.document.version })
          window.location.hash = knowledgeHref(app, scope, data.document.id, saved.id)
          refresh()
        }} />
        {data.selected.state !== 2 && <Form label={data.selected.state === 0 ? 'Publish approved version' : 'Retire version'} save={async () => {
          const action = data.selected.state === 0 ? 'publish' : 'retire'
          if (!window.confirm(action === 'publish' ? 'Publish this reviewed version?' : 'Retire this version?')) return
          await mutate(base + '/' + document + '/versions/' + data.selected.id + '/' + action, 'POST', { version: data.document.version })
          refresh()
        }} />}
      </>}
    </section>}</Loaded>
  </>

  return <>
    <section className="registry-panel"><h2>Search published knowledge</h2>
      <form className="registry-form" onSubmit={event => {
        event.preventDefault()
        const fields = new FormData(event.currentTarget)
        const params = new URLSearchParams({ q: String(fields.get('q')) })
        if (fields.get('type')) params.set('type', String(fields.get('type')))
        setSearch(params.toString()); refresh()
      }}>
        <label>Search knowledge<input name="q" required maxLength={600} /></label>
        <TypeSelect /><button className="action-button">Search</button>
      </form>
      {search && <Loaded value={hits}>{items => <SearchHits items={items} app={app} scope={scope} />}</Loaded>}
    </section>
    <section className="registry-panel"><h2>Documents</h2>
      <form className="registry-form" onSubmit={event => {
        event.preventDefault()
        const params = new URLSearchParams()
        for (const [key, value] of new FormData(event.currentTarget)) if (value) params.set(key, String(value))
        setPage(1); setFilter('&' + params)
      }}>
        <TypeSelect />
        {session.isAdmin && <label>Publication<select name="state"><option value="">All states</option>{states.map((state, i) => <option key={state} value={i}>{state}</option>)}</select></label>}
        <label>Sort<select name="sort"><option value="updated">Last updated</option><option value="title">Title</option></select></label>
        <button className="action-button">Apply filters</button>
      </form>
      <Loaded value={list}>{result => result.items.length === 0 ? <p>No documents.</p> : <>
        <ul className="registry-list">{result.items.map(item => <li key={item.id}>
          <a className="registry-link" href={knowledgeHref(app, scope, item.id)}>{item.title}</a>
          {' · '}{types[item.type]} · {states[item.state]} · {item.currentVersion ? 'Version ' + item.currentVersion : 'Awaiting approval'}
          {' · '}{new Date(item.updatedUtc).toLocaleString()}
        </li>)}</ul>
        {page > 1 && <button className="action-button" onClick={() => setPage(page - 1)}>Previous page</button>}
        {result.hasMore && page < 200 && <button className="action-button" onClick={() => setPage(page + 1)}>Next page</button>}
      </>}</Loaded>
    </section>
    {session.isAdmin && <section className="registry-panel"><h2>Import Markdown draft</h2>
      <Form label="Create draft" save={async form => {
        const created = await mutate<{ id: number }>(base, 'POST', { title: form.get('title'), source: form.get('source'),
          type: Number(form.get('type')), incidentId: Number(form.get('incident')) || null,
          markdown: form.get('markdown'), allowFixtureAnalysis: form.has('fixture') })
        window.location.hash = knowledgeHref(app, scope, created.id)
      }}>
        <label>Title<input name="title" required maxLength={160} /></label>
        <label>Source identifier<input name="source" required maxLength={180} /></label>
        <TypeSelect required />
        <label>Resolved incident ID<input name="incident" type="number" min="1" /></label>
        <label><input name="fixture" type="checkbox" /> Allow local fixture analysis</label>
        <label>Markdown<textarea name="markdown" required maxLength={40000} value={markdown} onChange={event => setMarkdown(event.target.value)} /></label>
      </Form>
      {markdown && <><h3>Preview</h3><Markdown text={markdown} /></>}
    </section>}
  </>
}

function TypeSelect({ required = false }: { required?: boolean }) {
  return <label>Document type<select name="type">{!required && <option value="">All types</option>}
    {types.map((type, i) => <option key={type} value={i}>{type}</option>)}</select></label>
}

function DraftEditor({ data, save }: { data: Detail; save: (value: string) => Promise<void> }) {
  const [text, setText] = useState(data.markdown)
  return <>
    <h3>{data.selected.state === 0 ? 'Edit draft' : 'Prepare new draft'}</h3>
    <Form label="Save draft" save={() => save(text)}>
      <label>Draft Markdown<textarea required maxLength={40000} value={text} onChange={event => setText(event.target.value)} /></label>
    </Form>
    <h3>Draft preview</h3><Markdown text={text} />
  </>
}

function SearchHits({ items, app, scope }: { items: Hit[]; app: string | number; scope: string | number }) {
  return items.length === 0 ? <p>No matching published knowledge.</p> : <ul className="registry-list">{items.map(item => <li key={item.chunkId}>
    <a className="registry-link" href={knowledgeHref(app, scope, item.documentId, item.versionId, item.chunkId)}>{item.title} · {item.heading}</a>
    <p>{types[item.type]} · Version {item.version} · Relevance {item.score.toFixed(2)}</p>
    <p>{item.excerpt}</p>
  </li>)}</ul>
}

export function IncidentKnowledge({ application, scope, rule, onUnauthorized }: {
  application: number; scope: number; rule: number | null; onUnauthorized: () => void
}) {
  const terms = ['', 'HTTP 500', 'SQL command timeout', 'database connection failure']
  const [query, setQuery] = useState(terms[rule ?? 0] ?? '')
  const [revision, setRevision] = useState(0)
  const hits = useRead<Hit[]>(query ? '/api/scopes/' + scope + '/knowledge/search?q=' + encodeURIComponent(query) : '', onUnauthorized, revision)
  return <section className="registry-panel"><h2>Relevant knowledge</h2>
    <form className="registry-form" onSubmit={event => {
      event.preventDefault()
      setQuery(String(new FormData(event.currentTarget).get('query')).trim()); setRevision(value => value + 1)
    }}><label>Search related knowledge<input name="query" defaultValue={query} required maxLength={600} /></label>
      <button className="action-button">Find knowledge</button></form>
    {query && <Loaded value={hits}>{items => <SearchHits items={items} app={application} scope={scope} />}</Loaded>}
  </section>
}
