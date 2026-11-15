import { useCallback, useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import {
  Activity, ArrowUpRight, Braces, CircleAlert, CircleCheck, LayoutDashboard,
  LoaderCircle, Menu, Moon, RefreshCw, Server, Sun,
} from 'lucide-react'
import { livenessPath } from './api/liveness'
import { useApiLiveness } from './api/use-api-liveness'
import { Card, CardContent, CardHeader, CardTitle } from './components/ui/card'
import { errorMessage, request } from './api/registry'
import type { Session } from './api/registry'
import { RegistryPage } from './registry/RegistryPage'
import { TelemetryPage } from './telemetry/TelemetryPage'
import { KnowledgePage } from './knowledge/KnowledgePage'
import { OperationsPage } from './operations/OperationsPage'
import { IncidentsPage } from './incidents/IncidentsPage'
import { DataSourcesPage } from './telemetry/DataSourcesPage'

type Theme = 'light' | 'dark'

const statusDetails = {
  checking: { label: 'Checking API', icon: LoaderCircle, tone: 'neutral' },
  connected: { label: 'API connected', icon: CircleCheck, tone: 'success' },
  unavailable: { label: 'API unavailable', icon: CircleAlert, tone: 'error' },
} as const

const timeFormat = new Intl.DateTimeFormat(undefined, { timeStyle: 'medium' })

function initialTheme(): Theme {
  const saved = window.localStorage.getItem('opspilot-theme')
  if (saved === 'light' || saved === 'dark') return saved
  return window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light'
}

export default function App() {
  const [page, setPage] = useState(() => window.location.hash.slice(1))
  const [session, setSession] = useState<Session | null>(null)
  const [sessionError, setSessionError] = useState('')
  const [sessionVersion, setSessionVersion] = useState(0)
  const [signingOut, setSigningOut] = useState(false)
  const refreshSession = useCallback(() => {
    setSession(null)
    setSessionError('')
    setSessionVersion(current => current + 1)
  }, [])
  const [theme, setTheme] = useState(initialTheme)
  const [navigationOpen, setNavigationOpen] = useState(false)
  const { status, checkedAt, refresh } = useApiLiveness()
  const { label, icon: StatusIcon, tone } = statusDetails[status]
  const themeLabel = theme === 'dark' ? 'Use light theme' : 'Use dark theme'
  const telemetryPage = page === 'telemetry' || page.startsWith('telemetry?')
  const incidentPage = /^incidents(?:\/\d+)?(?:\?|$)/.test(page)
  const knowledgePage = /^knowledge(?:\/\d+)?(?:\?|$)/.test(page)
  const operationsPage = page === 'operations'
  const dataSourcesPage = page === 'data-sources'
  const registryPage = dataSourcesPage || operationsPage || knowledgePage || incidentPage || telemetryPage || page === 'applications' || /^applications\/\d+$/.test(page) || page === 'environments'

  useEffect(() => {
    const readPage = () => {
      setPage(window.location.hash.slice(1))
      setNavigationOpen(false)
    }
    window.addEventListener('hashchange', readPage)
    return () => window.removeEventListener('hashchange', readPage)
  }, [])

  useEffect(() => {
    const controller = new AbortController()
    request<Session>('/auth/session', { signal: controller.signal }).then(
      data => { if (!controller.signal.aborted) setSession(data) },
      error => { if (!controller.signal.aborted) setSessionError(errorMessage(error)) },
    )
    return () => controller.abort()
  }, [sessionVersion])

  useEffect(() => {
    document.documentElement.dataset.theme = theme
    window.localStorage.setItem('opspilot-theme', theme)
  }, [theme])

  async function signOut(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = event.currentTarget
    const field = form.elements.namedItem('__RequestVerificationToken')
    if (!(field instanceof HTMLInputElement)) return
    setSigningOut(true)
    try {
      // A recent session request in another tab can change the antiforgery cookie.
      const current = await request<Session>('/auth/session')
      if (!current.signedIn || !current.csrfToken) {
        refreshSession()
        return
      }
      field.value = current.csrfToken
      form.submit()
    } catch (failure) {
      setSessionError(errorMessage(failure))
    } finally {
      setSigningOut(false)
    }
  }

  return (
    <div className="app-shell">
      <a className="skip-link" href="#dashboard">Skip to dashboard</a>

      <aside id="workspace-navigation" className="sidebar" data-open={navigationOpen}>
        <a className="brand" href="#dashboard" onClick={() => setNavigationOpen(false)}>
          <span className="brand-icon"><Activity size={21} aria-hidden="true" /></span>
          <span>Incident<span className="brand-accent">Prism</span></span>
        </a>

        <nav aria-label="Workspace">
          <a className="sidebar-link" href="#dashboard" aria-current={registryPage ? undefined : 'page'} onClick={() => setNavigationOpen(false)}>
            <LayoutDashboard size={18} aria-hidden="true" />
            Dashboard
          </a>
          {session?.canReadRegistry && <>
            <a className="sidebar-link" href="#applications" aria-current={page.startsWith('applications') ? 'page' : undefined}>Applications</a>
            <a className="sidebar-link" href="#environments" aria-current={page === 'environments' ? 'page' : undefined}>Environments</a>
            <a className="sidebar-link" href="#telemetry" aria-current={telemetryPage ? 'page' : undefined}>Telemetry</a>
            {session.isAdmin && <a className="sidebar-link" href="#data-sources" aria-current={dataSourcesPage ? 'page' : undefined}>Data Sources</a>}
            <a className="sidebar-link" href="#incidents" aria-current={incidentPage ? 'page' : undefined}>Incidents</a>
            <a className="sidebar-link" href="#knowledge" aria-current={knowledgePage ? 'page' : undefined}>Knowledge</a>
            {session?.isAdmin && <a className="sidebar-link" href="#operations" aria-current={operationsPage ? 'page' : undefined}>Operations</a>}
            {session.isAdmin && session.apiDocumentationAvailable &&
              <a className="sidebar-link" href="/swagger">API Documentation</a>}
          </>}
        </nav>
      </aside>

      <div className="workspace">
        <header className="topbar">
          <div className="flex items-center gap-3">
            <button
              type="button"
              className="icon-button mobile-menu"
              aria-label={navigationOpen ? 'Hide navigation' : 'Show navigation'}
              aria-controls="workspace-navigation"
              aria-expanded={navigationOpen}
              onClick={() => setNavigationOpen((open) => !open)}
            >
              <Menu size={20} aria-hidden="true" />
            </button>
            <span className="topbar-title">Workspace</span>
          </div>
          <div className="session-controls">
            {sessionError && <button type="button" className="action-button" onClick={refreshSession}>Retry session</button>}
            {session?.signedIn && session.csrfToken && <>
              <span className="session-name">{session.displayName ?? 'Signed in'}</span>
              <form method="post" action="/auth/logout" onSubmit={signOut}>
                <input type="hidden" name="__RequestVerificationToken" value={session.csrfToken} />
                <button className="action-button" disabled={signingOut}>Sign out</button>
              </form>
            </>}
            {session && !session.signedIn && session.canSignIn && <a className="action-button" href="/auth/login">Sign in</a>}
            <button
            type="button"
            className="icon-button"
            aria-label={themeLabel}
            title={themeLabel}
            onClick={() => setTheme(theme === 'dark' ? 'light' : 'dark')}
          >
            {theme === 'dark' ? <Sun size={18} aria-hidden="true" /> : <Moon size={18} aria-hidden="true" />}
            </button>
          </div>
        </header>

        <main id="dashboard" className="dashboard" tabIndex={-1}>
          {registryPage ? <div className="registry-page">
            {sessionError ? <p role="alert">{sessionError}</p>
              : !session ? <p role="status">Checking session…</p>
              : !session.signedIn ? <section className="registry-panel">
                <h1>Sign in required</h1>
                {session.canSignIn ? <a className="action-button" href="/auth/login">Sign in to IncidentPrism</a>
                  : <p>Sign-in is unavailable. Ask your administrator to configure the identity provider.</p>}
              </section>
              : !session.canReadRegistry ? <section className="registry-panel"><h1>Access denied</h1>
                <p>This identity cannot access the registry.</p></section>
              : telemetryPage ? <TelemetryPage key={page} session={session} onUnauthorized={refreshSession} />
              : dataSourcesPage ? session.isAdmin ? <DataSourcesPage session={session} onUnauthorized={refreshSession} />
                : <p role="alert">Administrator access is required.</p>
              : incidentPage ? <IncidentsPage key={page} page={page} session={session} onUnauthorized={refreshSession} />
              : knowledgePage ? <KnowledgePage key={page} page={page} session={session} onUnauthorized={refreshSession} />
              : operationsPage ? session.isAdmin ? <OperationsPage onUnauthorized={refreshSession} /> : <p role="alert">Administrator access is required.</p>
              : <RegistryPage key={page} session={session} page={page} onUnauthorized={refreshSession} />}
          </div> : <>
          <div className="page-heading">
            <h1>Dashboard</h1>
            <p>Intelligent Observability &amp; Incident Management</p>
          </div>

          <div className="dashboard-grid">
            <Card aria-labelledby="api-health-title">
              <CardHeader>
                <span className="feature-icon"><Server size={21} aria-hidden="true" /></span>
                <div>
                  <CardTitle id="api-health-title">API health</CardTitle>
                  <p className="card-description">Liveness of the ASP.NET Core process.</p>
                </div>
              </CardHeader>
              <CardContent>
                <div className="health-result" role="status">
                  <div className="status-heading" data-tone={tone}>
                    <StatusIcon size={19} className={status === 'checking' ? 'motion-safe:animate-spin' : ''} aria-hidden="true" />
                    <span>{label}</span>
                  </div>
                  {status === 'unavailable' && (
                    <p className="card-description">Start the backend on port 5080 or check its logs, then retry.</p>
                  )}
                </div>
                <dl className="health-details">
                  <div>
                    <dt>Endpoint</dt>
                    <dd><code>{livenessPath}</code></dd>
                  </div>
                  <div>
                    <dt>Last checked</dt>
                    <dd>{checkedAt ? <time dateTime={checkedAt.toISOString()}>{timeFormat.format(checkedAt)}</time> : 'Pending'}</dd>
                  </div>
                </dl>
                <button type="button" className="action-button" disabled={status === 'checking'} onClick={refresh}>
                  <RefreshCw size={15} aria-hidden="true" />
                  Check now
                </button>
              </CardContent>
            </Card>

            {session?.apiDocumentationAvailable && (
              <Card aria-labelledby="api-reference-title">
                <CardHeader>
                  <span className="feature-icon"><Braces size={21} aria-hidden="true" /></span>
                  <div>
                    <CardTitle id="api-reference-title">API reference</CardTitle>
                    <p className="card-description">Explore the API and try requests with your administrator session.</p>
                  </div>
                </CardHeader>
                <CardContent>
                  <a className="action-button" href="/swagger">
                    Open Swagger UI
                    <ArrowUpRight size={16} aria-hidden="true" />
                  </a>
                </CardContent>
              </Card>
            )}
          </div>
          </>}
        </main>
        <footer className="dashboard py-4 text-sm">Monitor. Detect. Investigate. Resolve.</footer>
      </div>
    </div>
  )
}
