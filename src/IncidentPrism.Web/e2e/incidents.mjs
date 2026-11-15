
import assert from 'node:assert/strict'
import { spawn, execFileSync } from 'node:child_process'
import { once } from 'node:events'
import { mkdir, mkdtemp, writeFile, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { performance } from 'node:perf_hooks'
import { randomBytes } from 'node:crypto'
import { chromium, request } from 'playwright'
import { verifySqlDataSources } from './sql-data-sources.mjs'
import { verifySwagger } from './swagger.mjs'

const root = process.cwd()
function setting(name) {
  const value = process.env[name]
  assert.ok(value, 'Set ' + name + ' before running the browser test.')
  return value
}
const accounts = [
  { name: setting('OPSPILOT_E2E_ADMIN'), password: setting('OPSPILOT_E2E_ADMIN_PASSWORD'),
    subject: setting('OPSPILOT_E2E_ADMIN_SUBJECT') },
  { name: setting('OPSPILOT_E2E_VIEWER'), password: setting('OPSPILOT_E2E_VIEWER_PASSWORD'),
    subject: setting('OPSPILOT_E2E_VIEWER_SUBJECT') },
]
const base = 'https://localhost:5173', api = 'http://127.0.0.1:5080'
const authority = 'http://127.0.0.1:8080/realms/opspilot-dev'
const database = 'OpsPilot_Test_' + randomBytes(16).toString('hex')
const sourceDatabase = process.env.OPSPILOT_E2E_SQL_DATA_SOURCES === 'yes' ? database + '_Logs' : null
const server = process.env.OPSPILOT_E2E_SQL_SERVER ?? 'lpc:localhost'
const connection = 'Server=' + server + ';Database=' + database + ';Integrated Security=true;Encrypt=true;TrustServerCertificate=true;Connect Timeout=5'
const clientSecret = setting('Authentication__Oidc__ClientSecret')
const relay = setting('Telemetry__Collector__Token')
const readKey = setting('Telemetry__Seq__ReadKey')
const cert = setting('OPSPILOT_VITE_TLS_CERT')
const key = setting('OPSPILOT_VITE_TLS_KEY')
const children = [], logs = []
const pilotLoad = process.env.OPSPILOT_RUN_PILOT_LOAD === 'yes'
const screenshotDir = process.env.OPSPILOT_E2E_SCREENSHOTS
const desktop = {width:1440,height:960}
const ignoreHTTPSErrors = process.env.OPSPILOT_E2E_TRUST_TLS !== 'yes'
let browser, created = false, sourceCreated = false
async function capture(target, name) {
  if (screenshotDir) await target.screenshot({
    path:join(screenshotDir,name+'.jpg'), type:'jpeg', quality:88, animations:'disabled',
  })
}
function sql(query, db = 'master') {
  return execFileSync('sqlcmd', ['-S',server,'-d',db,'-E','-C','-b','-Q',query], { windowsHide: true, encoding: 'utf8' })
}
function start(bin, args, cwd, env) {
  const child = spawn(bin, args, { cwd, env: { ...process.env, ...env }, windowsHide:true })
  children.push(child)
  for (const stream of [child.stdout,child.stderr]) stream.on('data', data => logs.push(data.toString()))
  return child
}
async function waitFor(check) {
  for (let i=0;i<60;i++) {
    try { const result=await check(); if(result) return result } catch(error) { if(i===59) throw error }
    await delay(300)
  }
  throw new Error('Timed out waiting for infrastructure or telemetry.')
}
async function login(page, account) {
  await page.goto(base+'/auth/login')
  await page.locator('#username').fill(account.name)
  await page.locator('#password').fill(account.password)
  await page.locator('#kc-login').click()
  await page.waitForURL(base+'/')
  await page.getByRole('button',{name:'Sign out',exact:true}).waitFor()
}
async function http(page, method, path, data, expected=200) {
  const csrf = method === 'GET' ? null : (await (await page.request.get(base+'/auth/session')).json()).csrfToken
  const response=await page.request.fetch(base+path,{method,data,headers:csrf?{'X-CSRF-TOKEN':csrf}:{}})
  if(response.status()!==expected) assert.fail(method+' '+path+' returned '+response.status()+' expected '+expected+' '+(expected===201?'':await response.text()))
  return expected===204 || expected>=400 ? null : response.json()
}
try {
  if (screenshotDir) await mkdir(screenshotDir,{recursive:true})
  sql('CREATE DATABASE ['+database+']'); created=true
  sql('ALTER DATABASE ['+database+'] SET COMPATIBILITY_LEVEL=160')
  if (sourceDatabase) {
    sql('CREATE DATABASE ['+sourceDatabase+']'); sourceCreated=true
    sql(`CREATE TABLE dbo.ActivityEvents (RecordNumber int IDENTITY PRIMARY KEY, OccurredAt datetime2(7),
        Priority nvarchar(20), EventCode nvarchar(30), PrivateMessage nvarchar(max));
      INSERT dbo.ActivityEvents VALUES ('2026-01-01T12:00:00.1234567','Routine','started','private browser fixture');`, sourceDatabase)
  }
  execFileSync('dotnet',['ef','database','update','--project','src/IncidentPrism.Infrastructure','--startup-project','src/IncidentPrism.Api','--configuration','Release','--no-build'],{
    env:{...process.env,ConnectionStrings__OpsPilot:connection},stdio:'ignore'
  })
  sql('DBCC CHECKIDENT (ApplicationEnvironments, RESEED, '+(10000+randomBytes(4).readUInt32LE()%1000000000)+')',database)
  const startApi=(analysisEnabled=true, releaseRoot=root)=>start('dotnet',
    ['bin/Release/net10.0/IncidentPrism.Api.dll','--urls',api],join(releaseRoot,'src','IncidentPrism.Api'),{
    Analysis__Enabled:String(analysisEnabled), Analysis__Provider:'fixture', Analysis__AllowBillableCalls:'false',
    Operations__Enabled:'true', Operations__IntervalSeconds:'5',
    Operations__CollectorHealth:'http://127.0.0.1:13133/', Operations__CollectorMetrics:'http://127.0.0.1:8888/metrics',
    Analysis__AllowViewerReports:'true',
    ASPNETCORE_ENVIRONMENT:'Development', ConnectionStrings__OpsPilot:connection, Detection__Enabled:'true', Detection__PollSeconds:'2', Detection__LatenessSeconds:'1',
    Authentication__Oidc__Enabled:'true', Authentication__Oidc__Authority:authority,
    Authentication__Oidc__ClientId:'opspilot-web', Authentication__Oidc__ClientSecret:clientSecret,
    Telemetry__Collector__Url:'http://127.0.0.1:4318',Telemetry__Collector__Token:relay,
    Telemetry__Seq__Url:'http://127.0.0.1:5341',Telemetry__Seq__ReadKey:readKey,
    ...(sourceDatabase ? {
      Analysis__RequestsPerUserPerHour:'6',
      ConnectionStrings__SlNewLogs:'Server=localhost;Database=SL_New;Integrated Security=True;Encrypt=True;TrustServerCertificate=True',
      SqlLogs__Profiles__browser__Endpoint:server,
      SqlLogs__Profiles__browser__Databases__0:sourceDatabase,
      SqlLogs__Profiles__browser__Name:'Browser SQL fixture',
      ConnectionStrings__browser:connection.replace('Database='+database, 'Database='+sourceDatabase),
    } : {}),
  })
  let apiChild=startApi()
  start(process.execPath,['node_modules/vite/bin/vite.js'],root+'/src/IncidentPrism.Web',{
    OPSPILOT_VITE_TLS_CERT:cert,OPSPILOT_VITE_TLS_KEY:key
  })
  await waitFor(async()=> (await fetch(api+'/health/live')).ok)
  browser=await chromium.launch({channel:process.env.OPSPILOT_E2E_BROWSER ?? 'msedge'})
  const frontend = await request.newContext({ignoreHTTPSErrors, timeout:1000})
  try { await waitFor(async()=> (await frontend.get(base)).ok()) }
  finally { await frontend.dispose() }
  const admin=await browser.newPage({ignoreHTTPSErrors,viewport:desktop})
  const viewer=await browser.newPage({ignoreHTTPSErrors,viewport:desktop})
  await admin.goto(base)
  await admin.getByText('API connected',{exact:true}).waitFor()
  await login(admin,accounts[0]); await login(viewer,accounts[1])
  const issuer = authority.replaceAll("'","''"), subject=accounts[0].subject.replaceAll("'","''")
  sql('INSERT dbo.UserRoles (UserId, RoleId) SELECT UserId, 1 FROM dbo.Users WHERE Issuer=N\''+issuer+'\' AND Subject=N\''+subject+'\'',database)
  const runId=randomBytes(4).toString('hex')
  const application=await http(admin,'POST','/api/applications',{slug:'samples-'+runId,displayName:'Sample system'},201)
  const environment=await http(admin,'POST','/api/environments',{code:'dev',displayName:'Development'},201)
  const otherEnv=await http(admin,'POST','/api/environments',{code:'private',displayName:'Private'},201)
  const app='/api/applications/'+application.applicationId
  const association=await http(admin,'POST',app+'/environments',{environmentId:environment.environmentId},201)
  const other=await http(admin,'POST',app+'/environments',{environmentId:otherEnv.environmentId},201)
  const scope='/api/scopes/'+association.applicationEnvironmentId
  const otherScope='/api/scopes/'+other.applicationEnvironmentId
  const upstream=await http(admin,'POST',scope+'/services',{namespace:'sample',name:'upstream-'+runId},201)
  const downstream=await http(admin,'POST',scope+'/services',{namespace:'sample',name:'downstream-'+runId},201)
  await http(admin,'POST',scope+'/services',{namespace:'sample',name:'upstream-'+runId},409)
  if (screenshotDir) {
    await admin.goto(base+'/#applications')
    await admin.getByRole('link',{name:'Sample system',exact:true}).waitFor()
    await capture(admin,'application-registry')
  }
  const users=await http(admin,'GET','/api/access/users')
  const viewerSubject=accounts[1].subject.replaceAll(String.fromCharCode(39),String.fromCharCode(39).repeat(2))
  const viewerId=Number(sql('SET NOCOUNT ON; SELECT UserId FROM dbo.Users WHERE Subject=N'+String.fromCharCode(39)+viewerSubject+String.fromCharCode(39),database).match(/\d+/)?.[0])
  const user=users.find(item=>item.userId===viewerId)
  assert.ok(user)
  for (const [role,port,registration] of [['upstream',5191,upstream],['downstream',5192,downstream]]) {
    start('dotnet',['bin/Release/net10.0/IncidentPrism.SampleServices.dll','--urls','http://127.0.0.1:'+port],root+'/samples/IncidentPrism.SampleServices',{
      SampleService:role, OTEL_EXPORTER_OTLP_ENDPOINT:api+'/otlp',OTEL_EXPORTER_OTLP_PROTOCOL:'http/protobuf',
      OTEL_EXPORTER_OTLP_HEADERS:'Authorization=Bearer%20'+registration.token,
      OTEL_BSP_SCHEDULE_DELAY:'250',OTEL_BLRP_SCHEDULE_DELAY:'250',
      OTEL_TRACES_SAMPLER:'always_on'
    })
  }
  await waitFor(async()=> (await fetch('http://127.0.0.1:5191/work/ready')).status===404)
  await waitFor(async()=> (await fetch('http://127.0.0.1:5192/work/ready')).status===404)

  const endpoints = scope+'/incidents', fragment = '?application='+application.applicationId+'&scope='+association.applicationEnvironmentId
  await http(admin,'POST',scope+'/grants',{userId:user.userId,roleId:2},204)
  await http(viewer,'GET',otherScope+'/incidents',undefined,404)
  await http(viewer,'POST',endpoints,{title:'Forbidden incident',severity:1},403)
  await verifySwagger({browser, admin, viewer, base, scope, otherScope, http, runId})
  const knowledgePath=scope+'/knowledge'
  await admin.goto(base+'/')
  await admin.goto(base+'/#knowledge'+fragment)
  await admin.getByRole('heading',{name:'Import Markdown draft',exact:true}).waitFor()
  await admin.locator('input[name=title]').fill('SQL timeout runbook')
  await admin.locator('input[name=source]').fill('runbooks/sql-timeout.md')
  await admin.locator('input[name=fixture]').check()
  await admin.locator('textarea[name=markdown]').fill('# Diagnose timeout\nSQL command timeout. Check lock waits.\n<img src=x onerror=alert(99)>')
  await admin.getByRole('button',{name:'Create draft',exact:true}).click()
  await admin.getByRole('heading',{name:'SQL timeout runbook',exact:true}).waitFor()
  assert.equal(await admin.locator('.knowledge-markdown img').count(),0)
  const runbooks=await http(admin,'GET',knowledgePath)
  const documentPath=knowledgePath+'/'+runbooks.items[0].id
  const draft=await http(admin,'GET',documentPath)
  await http(viewer,'GET',documentPath,undefined,404)
  const acceptPublication=dialog=>dialog.accept()
  admin.on('dialog',acceptPublication)
  await admin.getByRole('button',{name:'Publish approved version',exact:true}).click()
  await admin.getByText('Runbook · Version 1 · Published',{exact:true}).waitFor()
  await admin.getByLabel('Draft Markdown').fill('# Updated timeout checks\nSQL command timeout. Inspect lock waits and query duration.')
  await admin.getByRole('button',{name:'Save draft',exact:true}).click()
  await admin.getByText('Runbook · Version 2 · Draft',{exact:true}).waitFor()
  await admin.getByRole('button',{name:'Publish approved version',exact:true}).click()
  await admin.getByText('Runbook · Version 2 · Published',{exact:true}).waitFor()
  const runbook=await http(admin,'GET',documentPath)
  await capture(admin,'knowledge-base')
  assert.match((await http(viewer,'GET',documentPath+'?version='+draft.selected.id)).markdown,/Check lock waits/)
  await admin.goto(base+'/#incidents'+fragment)
  await admin.getByText('No matching incidents.',{exact:true}).waitFor()
  async function generate(scenario,count) {
    const results=await Promise.all(Array.from({length:count},()=>fetch('http://127.0.0.1:5191/work/'+scenario)))
    assert.ok(results.every(result=>result.status===500))
    return Promise.all(results.map(result=>result.json()))
  }
  const begin=performance.now()
  const events=await generate('failure',5)
  await generate('database',3)
  await generate('connection',3)
  const thresholdCrossing=performance.now()
  let detectionPoll
  const incidents=await waitFor(async()=> {
    const items=(await http(admin,'GET',endpoints+'?origin=Automatic')).items
    const { worker } = await http(admin,'GET',endpoints+'/dashboard')
    if (worker.created > 0) detectionPoll = worker
    return items.length>=3 ? items : null
  })
  const detectionLatency=Math.round(performance.now()-begin)
  assert.deepEqual(incidents.map(item=>item.rule).sort(),[1,2,3])
  const timeoutIncident=incidents.find(item=>item.rule===2)
  const timeoutUrl=base+'/#incidents/'+timeoutIncident.id+fragment
  const timeoutAnalysis=endpoints+'/'+timeoutIncident.id+'/analysis'
  await admin.goto(timeoutUrl)
  await admin.getByRole('link',{name:/SQL timeout runbook · Updated timeout checks/}).waitFor()
  const ragPanel=admin.getByRole('region',{name:'AI Analysis'})
  const ragStart=performance.now()
  await ragPanel.getByRole('button',{name:'Analyze with AI',exact:true}).click()
  const cited=ragPanel.getByRole('link',{name:'Open cited knowledge section',exact:true})
  await cited.waitFor()
  const ragVisibleMs=Math.round(performance.now()-ragStart)
  const ragRun=(await http(admin,'GET',timeoutAnalysis)).runs[0]
  const ragReport=await http(admin,'GET',timeoutAnalysis+'/'+ragRun.id+'/report')
  assert.equal(ragReport.citations.find(item=>item.knowledge)?.knowledge.versionId,runbook.selected.id)
  sql(`SET QUOTED_IDENTIFIER ON;
     INSERT dbo.Incidents (ScopeId,ServiceId,Title,Severity,Status,Origin,[Rule],Fingerprint,OpenedUtc,UpdatedUtc,ResolvedUtc)
     SELECT ScopeId,ServiceId,'Reviewed historical timeout',Severity,3,1,[Rule],Fingerprint,
         DATEADD(day,-2,OpenedUtc),DATEADD(day,-1,OpenedUtc),DATEADD(day,-1,OpenedUtc)
     FROM dbo.Incidents WHERE Id=${timeoutIncident.id}`,database)
  const question={idempotencyKey:crypto.randomUUID(),investigation:true}
  await http(viewer,'POST',timeoutAnalysis,question,403)
  await http(admin,'POST',scope+'/grants',{userId:user.userId,roleId:3},204)
  await viewer.goto(base+'/')
  await viewer.goto(timeoutUrl)
  const workspace=viewer.getByRole('region',{name:'AI Investigation'})
  const agentStart=performance.now()
  const [agentResponse]=await Promise.all([
    viewer.waitForResponse(response=>response.url().endsWith('/analysis') && response.request().method()==='POST'),
    workspace.getByRole('button',{name:'Start investigation',exact:true}).click(),
  ])
  assert.equal(agentResponse.status(),202,await agentResponse.text())
  const terminal=await waitFor(async()=> {
    const run=(await http(viewer,'GET',timeoutAnalysis+'?investigation=true')).runs[0]
    return run?.status>=2 ? run : null
  })
  assert.equal(terminal.status,2,JSON.stringify({failure:terminal.failure,
    calls:await http(viewer,'GET',timeoutAnalysis+'/'+terminal.id+'/tools')}))
  await workspace.getByRole('heading',{name:'Observed facts',exact:true}).waitFor()
  const agentVisibleMs=Math.round(performance.now()-agentStart)
  const agent=(await http(viewer,'GET',timeoutAnalysis+'?investigation=true')).runs[0]
  const toolLog=await http(viewer,'GET',timeoutAnalysis+'/'+agent.id+'/tools')
  assert.deepEqual(toolLog.map(item=>item.tool),['failure_statistics','incident_trace','related_incidents','approved_runbooks'])
  assert.ok(toolLog.every(item=>item.status==='succeeded' && item.evidenceCount>0))
  if (screenshotDir) {
    await workspace.getByText(/Search approved runbooks · succeeded/).waitFor()
    await capture(workspace,'ai-investigation')
  }
  assert.equal(agent.providerRequests,5)
  const agentReport=await http(viewer,'GET',timeoutAnalysis+'/'+agent.id+'/report')
  assert.ok(agentReport.citations.some(item=>item.historicalIncidentId))
  assert.ok(agentReport.citations.some(item=>item.kind==='Statistics'))
  assert.equal(agentReport.citations.find(item=>item.knowledge)?.knowledge.versionId,runbook.selected.id)
  assert.equal((await http(viewer,'GET',endpoints+'/'+timeoutIncident.id)).incident.status,0)
  await workspace.getByRole('link',{name:'Open cited knowledge section',exact:true}).click()
  await viewer.locator('.knowledge-section[aria-current=true]').getByRole('heading',{name:'Updated timeout checks'}).waitFor()
  await http(admin,'DELETE',scope+'/grants/'+user.userId+'/3',undefined,204)
  await http(admin,'DELETE',scope+'/grants/'+user.userId+'/2',undefined,204)
  await http(viewer,'GET',timeoutAnalysis+'/'+agent.id+'/report',undefined,404)
  await http(admin,'POST',scope+'/grants',{userId:user.userId,roleId:2},204)
  await cited.click()
  await admin.getByText('Runbook · Version 2 · Published',{exact:true}).waitFor()
  await admin.locator('.knowledge-section[aria-current=true]').getByRole('heading',{name:'Updated timeout checks'}).waitFor()
  await http(viewer,'GET',documentPath)
  await http(admin,'DELETE',scope+'/grants/'+user.userId+'/2',undefined,204)
  await http(viewer,'GET',documentPath,undefined,404)
  await http(admin,'POST',scope+'/grants',{userId:user.userId,roleId:2},204)
  await admin.getByRole('button',{name:'Retire version',exact:true}).click()
  await admin.getByText('Runbook · Version 2 · Retired',{exact:true}).waitFor()
  assert.equal((await http(admin,'GET',knowledgePath+'/search?q=SQL%20command%20timeout')).length,0)
  await http(viewer,'GET',documentPath+'?version='+runbook.selected.id,undefined,404)
  const retiredReport=await http(admin,'GET',timeoutAnalysis+'/'+ragRun.id+'/report')
  assert.ok(retiredReport.citations.some(item=>item.kind==='Knowledge' && item.sourceUnavailable && !item.knowledge))
  admin.off('dialog',acceptPublication)
  const incident=incidents.find(item=>item.rule===1)
  const detailPath=endpoints+'/'+incident.id
  const detailUrl=base+'/#incidents/'+incident.id+fragment
  const analysisPath=detailPath+'/analysis'
  const evidence=(await http(viewer,'GET',detailPath+'/evidence')).items
  assert.equal(evidence.length,5)
  assert.ok(evidence.every(item=>events.some(event=>event.traceId===item.traceId)))
  await admin.goto(base+'/#incidents'+fragment)
  await admin.getByRole('button',{name:'Refresh dashboard',exact:true}).click()
  const httpIncidentLink=admin.getByRole('table').getByRole('link',{name:/Repeated HTTP 500 failures/})
  await httpIncidentLink.waitFor()
  if (screenshotDir) {
    await admin.getByRole('heading',{name:'Recently detected',exact:true}).waitFor()
    await capture(admin,'incident-dashboard')
  }
  await httpIncidentLink.click()
  await admin.getByRole('heading',{name:/Repeated HTTP 500 failures/}).waitFor()
  await admin.getByRole('link',{name:'Open log',exact:true}).first().click()
  await admin.getByRole('heading',{name:'Telemetry Explorer',exact:true}).waitFor()
  await admin.getByText('Application exception',{exact:false}).first().waitFor()
  await capture(admin.locator('section.registry-panel').filter({has: admin.getByRole('heading',{name:'Evidence log',exact:true})}),'telemetry-log')
  await admin.goto(detailUrl)
  await admin.getByRole('link',{name:'Open trace',exact:true}).first().click()
  await admin.getByRole('button',{name:'Related logs',exact:true}).waitFor()
  const spans=admin.locator('.telemetry-tree summary')
  await spans.first().waitFor()
  assert.ok(await spans.count() >= 2,'expected linked spans from the synthetic services')
  await capture(admin.locator('section.registry-panel').filter({has: admin.locator('.telemetry-tree')}),'distributed-trace')
  await viewer.goto(detailUrl)
  await viewer.getByRole('heading',{name:/Repeated HTTP 500 failures/}).waitFor()
  assert.equal(await viewer.getByRole('button',{name:'Acknowledge',exact:true}).count(),0)
  await http(viewer,'POST',analysisPath,{idempotencyKey:crypto.randomUUID()},403)
  await admin.goto(detailUrl)
  const ai=admin.getByRole('region',{name:'AI Analysis'})
  const aiStart=performance.now()
  const submitted=admin.waitForResponse(response=>response.url().endsWith('/analysis') &&
    response.request().method()==='POST' && response.status()===202)
  await ai.getByRole('button',{name:'Analyze with AI',exact:true}).click()
  const aiRun=await (await submitted).json()
  assert.ok(aiRun.status===0 || aiRun.status===1)
  await ai.getByRole('heading',{name:'Observed facts',exact:true}).waitFor()
  const aiVisibleMs=Math.round(performance.now()-aiStart)
  await ai.getByRole('heading',{name:'Possible root causes',exact:true}).waitFor()
  await capture(ai,'ai-analysis')
  const aiResult=await http(admin,'GET',analysisPath+'/'+aiRun.id+'/report')
  assert.equal(aiResult.report.incidentId,incident.id)
  assert.equal(aiResult.report.outcome,'analysis')
  assert.ok(aiResult.citations.some(item=>item.eventId))
  assert.ok(aiResult.citations.some(item=>item.traceId))
  assert.ok((await http(admin,'GET',analysisPath+'/'+aiRun.id)).providerMs>=0)
  await http(viewer,'GET',analysisPath+'/'+aiRun.id+'/report')
  await ai.getByRole('link',{name:'Open cited log',exact:true}).first().click()
  await admin.getByRole('heading',{name:'Telemetry Explorer',exact:true}).waitFor()
  await admin.getByText('Application exception',{exact:false}).first().waitFor()
  await admin.goto(detailUrl)
  await ai.getByRole('link',{name:'Open cited trace',exact:true}).first().click()
  await admin.getByRole('button',{name:'Related logs',exact:true}).waitFor()
  await admin.goto(detailUrl)
  await ai.getByRole('heading',{name:'Observed facts',exact:true}).waitFor()
  await admin.setViewportSize({width:390,height:844})
  assert.ok(await admin.evaluate(()=>document.documentElement.scrollWidth<=390),'mobile report width')
  await capture(ai,'ai-analysis-mobile')
  await admin.setViewportSize(desktop)
  await http(admin,'POST',scope+'/grants',{userId:user.userId,roleId:3},204)
  await admin.goto(detailUrl)
  await admin.getByRole('button',{name:'Acknowledge',exact:true}).click()
  await admin.getByRole('button',{name:'Begin investigation',exact:true}).click()
  await admin.getByText(/Development · Investigating · High/).waitFor()
  await admin.locator('select[name=assignee]').selectOption(String(user.userId))
  await Promise.all([admin.waitForResponse(response=>response.url().endsWith('/assign') && response.status()===204),admin.getByRole('button',{name:'Assign',exact:true}).click()])
  await waitFor(async()=> (await http(admin,'GET',detailPath)).incident.assignedUserId===user.userId); await admin.getByText('Assigned to '+user.displayName,{exact:false}).waitFor()
  await admin.locator('textarea[name=note]').fill('Reviewed the correlated failure trace.')
  await admin.getByRole('button',{name:'Add note',exact:true}).click()
  await admin.getByText('Reviewed the correlated failure trace.',{exact:true}).waitFor()
  await admin.getByLabel('Resolution explanation').fill('Synthetic incident resolved after verification.')
  admin.on('dialog',dialog=>dialog.accept())
  await admin.getByRole('button',{name:'Resolve',exact:true}).click()
  await admin.getByText('Synthetic incident resolved after verification.',{exact:true}).waitFor()
  assert.deepEqual((await http(admin,'GET',detailPath+'/timeline')).items.map(item=>item.kind),
    ['Detected',...Array(5).fill('DetectionOccurrence'),'Acknowledged','Investigating','Assignment','Note','Resolved'])
  if (screenshotDir) {
    await admin.evaluate(()=>window.scrollTo(0,0))
    await capture(admin,'incident-details')
    await capture(admin.getByRole('heading',{name:'Timeline',exact:true}).locator('..'),'incident-timeline')
  }
  await admin.getByRole('link',{name:/Incident list/}).click()
  await admin.locator('select[name=status]').selectOption('Resolved')
  await admin.getByRole('button',{name:'Apply filters',exact:true}).click()
  await admin.getByRole('table').getByText('Resolved',{exact:true}).first().waitFor()
  assert.equal(await admin.getByRole('table').getByRole('row').count(),3)
  await admin.setViewportSize({width:390,height:844})
  assert.ok(await admin.evaluate(()=>document.documentElement.scrollWidth<=390),'mobile page width')
  await admin.locator('input[name=title]').fill('Manually reported incident')
  await admin.getByRole('button',{name:'Create incident',exact:true}).click()
  await admin.getByRole('heading',{name:/Manually reported incident/}).waitFor()
  await http(admin,'DELETE',scope+'/grants/'+user.userId+'/2',undefined,204)
  await http(admin,'DELETE',scope+'/grants/'+user.userId+'/3',undefined,204)
  await http(viewer,'GET',detailPath+'/evidence',undefined,404)
  await http(viewer,'GET',analysisPath+'/'+aiRun.id+'/report',undefined,404)
  const verifySqlRecovery = sourceDatabase ? await verifySqlDataSources({
    admin, viewer, base, scope, otherScope, fragment, application, association, upstream, http, waitFor, capture,
    append: () => sql("INSERT dbo.ActivityEvents VALUES (SYSUTCDATETIME(),'Urgent',NULL,'private browser fixture');", sourceDatabase),
  }) : null
  const beforeRestart=(await http(admin,'GET',endpoints+'/dashboard')).incidents.checkpoints
  assert.equal(beforeRestart.length,3)
  const stopped=once(apiChild,'exit')
  apiChild.kill()
  await stopped
  const restartAt=performance.now(); apiChild=startApi()
  await waitFor(async()=> (await fetch(api+'/health/live')).ok)
  await waitFor(async()=> (await http(admin,'GET',endpoints+'/dashboard')).worker.state==='Running')
  await verifySqlRecovery?.()
  assert.equal((await http(admin,'GET',timeoutAnalysis+'/'+agent.id)).status,2)
  assert.equal((await http(admin,'GET',timeoutAnalysis+'/'+agent.id+'/tools')).length,4)
  assert.equal((await http(admin,'GET',analysisPath+'/'+aiRun.id)).status,2)
  const secondRun=await http(admin,'POST',analysisPath,{idempotencyKey:crypto.randomUUID()},202)
  await waitFor(async()=> (await http(admin,'GET',analysisPath+'/'+secondRun.id)).status===2)
  const recoveryMs=Math.round(performance.now()-restartAt); const times=[]; const detailTimes=[]
  for(let i=0;i<10;i++) {
    const t=performance.now()
    const dashboard=await http(admin,'GET',endpoints+'/dashboard')
    times.push(Math.round(performance.now()-t)); const detailAt=performance.now(); await http(admin,'GET',detailPath); detailTimes.push(Math.round(performance.now()-detailAt))
    assert.ok(dashboard.incidents.checkpoints.every(item=>Date.parse(item.watermarkUtc)>=Date.parse(beforeRestart.find(before=>before.rule===item.rule).watermarkUtc)))
  }
  assert.equal((await http(admin,'GET',endpoints+'?origin=Automatic')).items.length,sourceDatabase ? 5 : 4)
  assert.equal((await http(admin,'GET',detailPath+'/evidence')).items.length,5)
  await generate('failure',5)
  await waitFor(async()=> (await http(admin,'GET',endpoints+'?origin=Automatic')).items.filter(item=>item.rule===1).length===2)
  const resolved=await http(admin,'GET',detailPath)
  await http(admin,'POST',detailPath+'/transition',{version:resolved.version,status:0},409)
  const raw=Buffer.from([0x0a,0x00])
  const post=secret=>fetch(api+'/otlp/v1/logs',{method:'POST',headers:{'content-type':'application/x-protobuf',authorization:'Bearer '+secret},body:raw})
  assert.equal((await post(randomBytes(32).toString('hex'))).status,401)
  await http(admin,'PUT',scope+'/services/'+upstream.service.serviceRegistrationId,{enabled:false},204)
  assert.equal((await post(upstream.token)).status,401)
  if (screenshotDir) {
    await admin.setViewportSize(desktop)
    await waitFor(async()=> (await http(admin,'GET','/api/operations')).detection==='Running')
    await admin.goto(base+'/#operations')
    await admin.getByRole('heading',{name:'Dependency and worker status'}).waitFor()
    await capture(admin,'operations')
    await admin.goto(base+'/')
    await admin.getByRole('heading',{name:'Dashboard',exact:true}).waitFor()
    await admin.getByText('API connected',{exact:true}).waitFor()
    await capture(admin,'dashboard')
  }
  const fixtureExit=once(apiChild,'exit')
  apiChild.kill()
  await fixtureExit
  apiChild=startApi(false)
  await waitFor(async()=> (await fetch(api+'/health/live')).ok)
  await admin.goto(detailUrl)
  await ai.getByText('AI provider unavailable',{exact:true}).waitFor()
  await ai.getByRole('heading',{name:'Observed facts',exact:true}).waitFor()
  await waitFor(async()=> (await http(admin,'GET','/api/operations')).sql==='Healthy')
  await http(viewer,'GET','/api/operations',undefined,403)
  await admin.goto(base+'/#operations')
  await admin.getByRole('heading',{name:'Dependency and worker status'}).waitFor()
  if (process.env.OPSPILOT_E2E_SQL_OUTAGE === 'yes') {
    const readiness = async () => (await fetch(api+'/health/ready')).status
    await waitFor(async()=> (await readiness())===200)
    sql('ALTER DATABASE ['+database+'] SET OFFLINE WITH ROLLBACK IMMEDIATE')
    try {
      await waitFor(async()=> (await readiness())===503)
      assert.equal((await fetch(api+'/health/live')).status,200)
    } finally {
      sql('ALTER DATABASE ['+database+'] SET ONLINE')
    }
    const recoveryStarted = performance.now()
    await waitFor(async()=> (await readiness())===200)
    assert.equal((await http(admin,'GET',detailPath)).incident.id,incident.id)
    console.log(JSON.stringify({sqlOutage:'pass',recoveryMs:Math.round(performance.now()-recoveryStarted)}))
  }
  const priorRelease = process.env.OPSPILOT_E2E_PRIOR_RELEASE
  if (priorRelease) {
    const exit = once(apiChild,'exit')
    const rollbackStarted = performance.now()
    apiChild.kill()
    await exit
    apiChild = startApi(false, priorRelease)
    await waitFor(async()=> (await fetch(api+'/health/live')).ok)
    const rollbackAdmin = await browser.newPage({ignoreHTTPSErrors})
    const rollbackViewer = await browser.newPage({ignoreHTTPSErrors})
    await login(rollbackAdmin,accounts[0]); await login(rollbackViewer,accounts[1])
    assert.equal((await http(rollbackAdmin,'GET',detailPath)).incident.id,incident.id)
    assert.equal((await http(rollbackAdmin,'GET',detailPath+'/evidence')).items.length,5)
    await http(rollbackViewer,'GET',detailPath+'/evidence',undefined,404)
    await rollbackAdmin.close(); await rollbackViewer.close()
    const rollbackMs = Math.round(performance.now()-rollbackStarted)
    const priorExit = once(apiChild,'exit')
    apiChild.kill()
    await priorExit
    apiChild = startApi(false)
    await waitFor(async()=> (await fetch(api+'/health/live')).ok)
    assert.equal((await http(admin,'GET',detailPath)).incident.id,incident.id)
    console.log(JSON.stringify({applicationRollback:'pass',rollbackMs}))
  }
  if (pilotLoad) {
    const producers=[]
    const operators=[]
    const sessionCookies=async () => (await viewer.context().cookies()).filter(item=>item.name==='__Host-OpsPilot.Session')
      .map(item=>item.name+'='+item.value).join('; ')
    const cookies=await sessionCookies()
    assert.ok(cookies)
    for (let i=0;i<10;i++) {
      const target=i===0 ? association : await http(admin,'POST',app+'/environments',{environmentId:(await http(admin,
        'POST','/api/environments',{code:'pilot-'+i,displayName:'Pilot '+i},201)).environmentId},201)
      const id=target.applicationEnvironmentId
      const prefix='/api/scopes/'+id
      await http(admin,'POST',prefix+'/grants',{userId:user.userId,roleId:2},204)
      const producer=await http(admin,'POST',prefix+'/services',{namespace:'pilot',name:'load-'+i},201)
      producers.push({scope:id,token:producer.token})
      const item=i===0 ? incident.id : (await http(admin,'POST',prefix+'/incidents',{title:'Synthetic pilot load',severity:1},201)).id
      const paths=[prefix+'/incidents',prefix+'/incidents/dashboard',prefix+'/incidents/'+item,
        prefix+'/logs?limit=10',prefix+'/knowledge/search?q=SQL%20timeout',prefix+'/incidents/'+item+'/analysis']
      operators.push(...Array.from({length:2},()=>({cookie:cookies,paths})))
    }
    const work=await mkdtemp(join(tmpdir(),'opspilot-pilot-'))
    try {
      const fixture=join(work,'fixture.json')
      const cookieFile=join(work,'operator-session')
      await writeFile(cookieFile,cookies)
      await writeFile(fixture,JSON.stringify({producers,operators,browserOrigin:base,cookieFile}))
      const load=start(process.execPath,['deploy/pilot/load.mjs'],root,{
        OPSPILOT_LOAD_ORIGIN:api, OPSPILOT_LOAD_FIXTURE:fixture, OPSPILOT_SYNTHETIC_LOAD:'yes',
        NODE_EXTRA_CA_CERTS:cert,
      })
      load.stdout.pipe(process.stdout,{end:false})
      const finished=once(load,'exit')
      // The synthetic local IdP issues short-lived tokens. Reauthenticate before the session expires.
      const stopped = new AbortController()
      const refresh = (async () => {
        while (!stopped.signal.aborted) {
          await delay(120000, undefined, {signal:stopped.signal})
          await viewer.goto(base+'/auth/login')
          if (await viewer.locator('#username').isVisible()) {
            await viewer.locator('#username').fill(accounts[1].name)
            await viewer.locator('#password').fill(accounts[1].password)
            await viewer.locator('#kc-login').click()
          }
          await viewer.waitForURL(base+'/')
          await writeFile(cookieFile,await sessionCookies())
        }
      })().catch(error=>{if(!stopped.signal.aborted) throw error})
      let status
      try { [status]=await Promise.race([finished,refresh]) }
      finally { stopped.abort(); await refresh }
      assert.equal(status,0,'pilot load runner exit code')
      await admin.goto(base+'/auth/login')
      if (await admin.locator('#username').isVisible()) {
        await admin.locator('#username').fill(accounts[0].name)
        await admin.locator('#password').fill(accounts[0].password)
        await admin.locator('#kc-login').click()
      }
      await admin.waitForURL(base+'/')
      const operational=await http(admin,'GET','/api/operations')
      console.log(JSON.stringify({pilotOperations:{accepted:operational.ingestAccepted,
        unavailable:operational.ingestUnavailable,exportFailures:operational.exportFailures,
        queueSize:operational.queueSize,queueCapacity:operational.queueCapacity,staleCheckpoints:operational.staleCheckpoints}}))
    } finally { await rm(work,{recursive:true,force:true}) }
  }
  if (!pilotLoad) {
    await viewer.locator('input[name=__RequestVerificationToken]').evaluate(input=>{ input.value='stale' })
    const posted = viewer.waitForResponse(response=>new URL(response.url()).pathname==='/auth/logout' &&
      response.request().method()==='POST')
    await viewer.getByRole('button',{name:'Sign out',exact:true}).click()
    assert.equal((await posted).status(),302)
    const confirmLogout=viewer.locator('#kc-logout')
    const signInLink=viewer.getByRole('link',{name:'Sign in',exact:true})
    await Promise.race([confirmLogout.waitFor(),signInLink.waitFor()])
    if (await confirmLogout.isVisible()) await confirmLogout.click()
    await viewer.waitForURL(base+'/')
    await signInLink.waitFor()
    assert.equal((await (await viewer.request.get(base+'/auth/session')).json()).signedIn,false)
    await http(viewer,'GET','/api/operations',undefined,401)
  }
  console.log(JSON.stringify({status:'pass',detectionLatencyMs:detectionLatency,thresholdToVisibleMs:Math.round((begin+detectionLatency)-thresholdCrossing),detectionPoll,dashboardMs:times,
    dashboardP95Ms:[...times].sort((a,b)=>a-b)[Math.ceil(times.length*0.95)-1],detailP95Ms:Math.max(...detailTimes),recoveryMs,evidence:evidence.length,rules:incidents.map(item=>item.rule),aiVisibleMs,aiCitations:aiResult.citations.length,ragVisibleMs,ragCitations:ragReport.citations.length,agentVisibleMs,agentCitations:agentReport.citations.length,agentTools:toolLog.length}))


} catch(error) {
  console.error(logs.filter(line=>/AI analysis queue processing failed|AI run.*ended with/.test(line)).slice(-4).join('\n'))
  console.error(logs.filter(line=>/Detection slice failed|Incident detection poll failed/.test(line)).length+' detection worker failure messages')
  throw error
} finally {
  await browser?.close()
  for(const child of children) if(child.exitCode===null && child.signalCode===null){const exit=once(child,'exit');child.kill();await exit}
  if(created) sql('DROP DATABASE ['+database+']')
  if(sourceCreated) sql('DROP DATABASE ['+sourceDatabase+']')
}
