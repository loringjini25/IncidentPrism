import { useEffect, useState } from 'react'
import { ApiError, change, errorMessage, request } from '../api/registry'
import type { Session } from '../api/registry'

type Run = {
  id: number; status: number; provider: string; model: string; requestedUtc: string; finishedUtc: string | null;
  failure: string | null; attempts: number; inputTokens: number | null; outputTokens: number | null;
  providerMs: number | null; estimatedUsd: number | null; pricingVersion: string | null; providerRequests: number; question: string | null
}
type View = { available: boolean; canRequest: boolean; provider: string; runs: Run[] }
type Claim = { text: string; citations: string[] }
type Hypothesis = { text: string; confidence: string; supporting: string[]; conflicting: string[]; confirmation: string }
type Report = {
  outcome: string; summary: Claim; facts: Claim[]; hypotheses: Hypothesis[];
  investigation: Claim[]; remediation: Claim[]; missing: string[]
}
type Citation = {
  id: string; kind: string; observedUtc: string; text: string; timelineId: number | null;
  eventId: string | null; traceId: string | null; sourceUnavailable?: boolean;
  knowledge?: { documentId: number; versionId: number; chunkId: number } | null; historicalIncidentId?: number | null
}
type Activity = { sequence: number; tool: string; status: string; failure: string | null; evidenceCount: number;
  startedUtc: string; finishedUtc: string | null; observations?: string[] }
const toolNames: Record<string, string> = {
  incident_trace: 'Inspect linked trace', failure_statistics: 'Count scoped failures',
  related_incidents: 'Find related incidents', approved_runbooks: 'Search approved runbooks', unknown: 'Validate proposed tool',
}
type Result = { report: Report; citations: Citation[] }
const status = ['Pending', 'Running', 'Completed', 'Failed', 'Cancelled']
const failures: Record<string, string> = {
  provider_refused: 'The provider declined the request.',
  provider_incomplete: 'The provider returned an incomplete report.',
  provider_outcome_unknown: 'The provider outcome is unknown. Review usage before submitting a new run.',
  budget_exhausted: 'The daily analysis token budget is exhausted.',
  access_revoked: 'The requester no longer has access.',
  invalid_output: 'The provider output failed validation.',
  provider_rate_limited: 'The provider rate limit was reached.',
  configuration_changed: 'The queued run used an earlier provider configuration.',
  investigation_budget_exhausted: 'The investigation reached its execution budget.',
  investigation_timeout: 'The investigation reached its deadline.',
  resource_denied: 'The proposed diagnostic source was unavailable under current policy.',
  invalid_tool_arguments: 'The provider proposed an invalid diagnostic call.',
  duplicate_tool_request: 'The provider repeated a diagnostic call.',
}

export function AnalysisPanel({ endpoint, session, telemetryLink, incidentLink, knowledgeScope, onUnauthorized, investigation = false }: {
  endpoint: string; session: Session; telemetryLink: string; incidentLink: string; knowledgeScope: string; onUnauthorized: () => void
  investigation?: boolean
}) {
  const [view, setView] = useState<View>()
  const [selected, setSelected] = useState<number>()
  const [result, setResult] = useState<{ id: number; data: Result }>()
  const [before, setBefore] = useState(0)
  const [revision, setRevision] = useState(0)
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [key, setKey] = useState<string>()
  const [question, setQuestion] = useState('')
  const [activity, setActivity] = useState<{ id: number; steps: Activity[] }>()
  const run = view?.runs.find(item => item.id === selected) ?? view?.runs[0]
  const completed = run?.status === 2 ? run.id : undefined
  const runId = run?.id
  const runStatus = run?.status
  const title = investigation ? 'AI Investigation' : 'AI Analysis'

  useEffect(() => {
    const abort = new AbortController()
    let timer: number | undefined
    async function refresh() {
      try {
        const next = await request<View>(endpoint + '?before=' + before + '&investigation=' + investigation,
          { signal: AbortSignal.any([abort.signal, AbortSignal.timeout(8000)]) })
        if (abort.signal.aborted) return
        setView(next)
        setError('')
        if (next.runs.some(item => item.status < 2)) timer = window.setTimeout(refresh, 1500)
      } catch (failure) {
        if (abort.signal.aborted) return
        if (failure instanceof ApiError && failure.status === 401) onUnauthorized()
        setView(undefined)
        setResult(undefined)
        setError(errorMessage(failure))
      }
    }
    void refresh()
    return () => { abort.abort(); window.clearTimeout(timer) }
  }, [endpoint, before, revision, onUnauthorized, investigation])

  useEffect(() => {
    if (!investigation || !runId) return
    const abort = new AbortController()
    let timer: number | undefined
    async function progress(id: number) {
      try {
        const steps = await request<Activity[]>(endpoint + '/' + id + '/tools',
          { signal: AbortSignal.any([abort.signal, AbortSignal.timeout(8000)]) })
        if (abort.signal.aborted) return
        setActivity({ id, steps })
        if (runStatus === 0 || runStatus === 1) timer = window.setTimeout(() => { void progress(id) }, 1500)
      } catch (failure) {
        if (abort.signal.aborted) return
        if (failure instanceof ApiError && failure.status === 401) onUnauthorized()
        setActivity(undefined)
      }
    }
    void progress(runId)
    return () => { abort.abort(); window.clearTimeout(timer) }
  }, [endpoint, investigation, runId, runStatus, revision, onUnauthorized])

  useEffect(() => {
    if (!completed) return
    const abort = new AbortController()
    let timer: number | undefined
    async function readReport(id: number) {
      try {
        const data = await request<Result>(endpoint + '/' + id + '/report',
          { signal: AbortSignal.any([abort.signal, AbortSignal.timeout(8000)]) })
        if (!abort.signal.aborted) {
          setResult({ id, data })
          timer = window.setTimeout(() => { void readReport(id) }, 10000)
        }
      } catch (failure) {
        if (abort.signal.aborted) return
        if (failure instanceof ApiError && failure.status === 401) onUnauthorized()
        setResult(undefined)
        setError(errorMessage(failure))
      }
    }
    void readReport(completed)
    return () => { abort.abort(); window.clearTimeout(timer) }
  }, [endpoint, completed, revision, onUnauthorized])

  async function submit() {
    const idempotencyKey = key ?? crypto.randomUUID()
    setKey(idempotencyKey)
    setBusy(true)
    setError('')
    try {
      const created = await change<Run>(session, endpoint, 'POST',
        { idempotencyKey, investigation, question: investigation ? question.trim() || null : null })
      setKey(undefined)
      setSelected(created.id)
      setBefore(0)
      setRevision(value => value + 1)
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onUnauthorized()
      if (failure instanceof ApiError && failure.status >= 400 && failure.status < 500) setKey(undefined)
      setError(errorMessage(failure))
    } finally {
      setBusy(false)
    }
  }

  async function cancel(id: number) {
    setBusy(true)
    try {
      await change(session, endpoint + '/' + id + '/cancel', 'POST')
      setRevision(value => value + 1)
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onUnauthorized()
      setError(errorMessage(failure))
    } finally {
      setBusy(false)
    }
  }

  return <section className="registry-panel" aria-label={title}>
    <h2>{title}</h2>
    <p>AI-generated findings require engineering verification.</p>
    {error && <p role="alert">{error}</p>}
    {!view && !error && <p role="status">Loading analysis history…</p>}
    {view && <>
      <p>{view.available ? (view.provider === 'fixture' ? 'Fixture provider available' : 'OpenAI provider configured') : 'AI provider unavailable'}</p>
      <div className="registry-form">
        {investigation && view.canRequest && <label>Incident question (optional)
          <input value={question} maxLength={400} disabled={busy || Boolean(key)} onChange={event => setQuestion(event.target.value)} />
        </label>}
        {view.canRequest && <button className="action-button" disabled={busy} onClick={submit}>
          {busy ? 'Submitting…' : key ? 'Retry request' : investigation ? 'Start investigation' : 'Analyze with AI'}
        </button>}
        <button className="action-button" onClick={() => setRevision(value => value + 1)}>Refresh analysis</button>
        {before > 0 && <button className="action-button" onClick={() => setBefore(0)}>Latest runs</button>}
        {view.runs.length === 20 && <button className="action-button" onClick={() => setBefore(view.runs[19].id)}>Older runs</button>}
      </div>
      {view.runs.length === 0 && <p>No analysis runs.</p>}
      {run && <>
        <label className="incident-analysis-select">Analysis history
          <select value={run.id} onChange={event => { setError(''); setSelected(Number(event.target.value)) }}>
            {view.runs.map(item => <option key={item.id} value={item.id}>#{item.id} · {status[item.status]} · {new Date(item.requestedUtc).toLocaleString()}</option>)}
          </select>
        </label>
        <p role="status">{investigation ? 'Investigation' : 'Analysis'} {status[run.status]} · {run.provider} / {run.model}</p>
        {run.question && <p>Question · {run.question}</p>}
        {investigation && <>
          <h3>Diagnostic activity</h3>
          {activity?.id === run.id && activity.steps.length > 0 ? <ol className="registry-list">{activity.steps.map(step =>
            <li key={step.sequence}>{toolNames[step.tool] ?? step.tool} · {step.status}
              {step.finishedUtc && ' · ' + Math.max(0, Date.parse(step.finishedUtc) - Date.parse(step.startedUtc)) + ' ms'}
              {step.failure && ' · ' + (failures[step.failure] ?? step.failure)}
              {step.observations?.map(observation => <p key={observation}>{observation}</p>)}
            </li>)}</ol> : <p>{run.status < 2 ? 'Waiting for diagnostic activity.' : 'No diagnostic calls recorded.'}</p>}
          <p>{run.providerRequests} provider requests</p>
        </>}
        {run.status === 0 && view.canRequest && <button className="action-button" disabled={busy} onClick={() => cancel(run.id)}>Cancel pending run</button>}
        {run.failure && <p>{failures[run.failure] ?? 'Analysis failed. See the run status for the failure category.'}</p>}
        {run.finishedUtc && <p>Finished <time>{new Date(run.finishedUtc).toLocaleString()}</time> · Attempts {run.attempts}</p>}
        {run.inputTokens !== null && <p>{run.inputTokens} input tokens · {run.outputTokens} output tokens
          {run.estimatedUsd !== null && ' · Estimated USD ' + run.estimatedUsd + ' (' + run.pricingVersion + ')'}</p>}
        {run.providerMs !== null && <p>{investigation ? 'Investigation processing' : 'Provider latency'} {run.providerMs} ms</p>}
        {completed && result?.id !== completed && !error && <p role="status">Loading report…</p>}
        {completed && result?.id === completed && <InvestigationReport data={result.data} telemetryLink={telemetryLink}
          incidentLink={incidentLink} knowledgeScope={knowledgeScope} />}
      </>}
    </>}
    {!view && error && <button className="action-button" onClick={() => setRevision(value => value + 1)}>Retry loading analysis</button>}
  </section>
}

function InvestigationReport({ data, telemetryLink, incidentLink, knowledgeScope }: {
  data: Result; telemetryLink: string; incidentLink: string; knowledgeScope: string
}) {
  const { report, citations } = data
  const reference = (ids: string[]) => ids.map(id => <a key={id} className="registry-link"
    href={'#' + 'ai-citation-' + id} onClick={event => {
      event.preventDefault()
      const item = document.getElementById('ai-citation-' + id)
      item?.focus()
      item?.scrollIntoView({ block: 'nearest' })
    }}>{id}</a>)
  const claims = (items: Claim[]) => items.length > 0 ? <ul className="registry-list">{items.map((item, index) =>
    <li key={index}>{item.text} <span className="incident-citations">{reference(item.citations)}</span></li>)}</ul> : <p>None reported.</p>
  return <div className="incident-report">
    {report.outcome === 'insufficient_evidence' && <p><strong>Insufficient evidence</strong></p>}
    <h3>Summary</h3>
    <p>{report.summary.text} <span className="incident-citations">{reference(report.summary.citations)}</span></p>
    <h3>Observed facts</h3>{claims(report.facts)}
    <h3>Possible root causes</h3>
    {report.hypotheses.length === 0 ? <p>None proposed.</p> : <ul className="registry-list">{report.hypotheses.map((item, index) =>
      <li key={index}><strong>Hypothesis · {item.confidence} confidence</strong><p>{item.text}</p>
        <p>Supporting evidence <span className="incident-citations">{reference(item.supporting)}</span></p>
        <p>Conflicting evidence <span className="incident-citations">{item.conflicting.length ? reference(item.conflicting) : 'None cited'}</span></p>
        <p>Confirmation needed · {item.confirmation}</p>
      </li>)}</ul>}
    <h3>Investigation steps for review</h3>{claims(report.investigation)}
    <h3>Suggested remediation for review</h3>{claims(report.remediation)}
    <h3>Missing information</h3>
    <ul className="registry-list">{report.missing.map((item, index) => <li key={index}>{item}</li>)}</ul>
    <h3>Evidence citations</h3>
    <ul className="registry-list">{citations.map(item => {
      const observed = '&observed=' + encodeURIComponent(item.observedUtc)
      return <li tabIndex={-1} key={item.id} id={'ai-citation-' + item.id}>
        <strong>{item.id} · {item.kind}</strong><p>{item.text}</p>
        {item.eventId && <a className="registry-link" href={telemetryLink + '&event=' + encodeURIComponent(item.eventId) + observed}>Open cited log</a>}
        {item.traceId && <a className="registry-link" href={telemetryLink + '&trace=' + encodeURIComponent(item.traceId) + observed}>Open cited trace</a>}
        {item.timelineId && <a className="registry-link" href={incidentLink + '&timeline=' + item.timelineId}>Open timeline entry</a>}
        {item.knowledge && <a className="registry-link" href={'#knowledge/' + item.knowledge.documentId + knowledgeScope +
          '&version=' + item.knowledge.versionId + '&chunk=' + item.knowledge.chunkId}>Open cited knowledge section</a>}
        {item.sourceUnavailable && <p>Historical citation · source unavailable under current access or source policy.</p>}
        {item.historicalIncidentId && <a className="registry-link" href={'#incidents/' + item.historicalIncidentId + knowledgeScope}>
          Open related resolved incident</a>}
      </li>
    })}</ul>
  </div>
}
