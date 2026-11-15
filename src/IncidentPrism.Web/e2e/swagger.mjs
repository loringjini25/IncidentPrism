import assert from 'node:assert/strict'

export async function verifySwagger({browser, admin, viewer, base, scope, otherScope, http, runId}) {
  const guest = await browser.newPage({ignoreHTTPSErrors:process.env.OPSPILOT_E2E_TRUST_TLS !== 'yes'})
  try {
    for (const path of ['/swagger', '/swagger/swagger-ui-bundle.js', '/openapi/v1.json']) {
      await http(guest,'GET',path,undefined,401)
      await http(viewer,'GET',path,undefined,403)
    }
  } finally { await guest.close() }

  await http(viewer,'GET',scope+'/incidents')
  await http(viewer,'GET',otherScope+'/incidents',undefined,404)
  assert.equal(await viewer.getByRole('link',{name:'API Documentation',exact:true}).count(),0)
  const document = await http(admin,'GET','/openapi/v1.json')
  assert.equal(document.info.title,'IncidentPrism API')
  assert.equal(document.info.version,'v1')
  assert.ok(Object.keys(document.paths).length > 30)
  assert.ok(document.paths['/api/environments'].post.requestBody.content['application/json'].schema)
  assert.ok(document.paths['/api/environments'].post.responses['201'].content['application/json'].schema)
  const groups = new Set(Object.values(document.paths).flatMap(path =>
    Object.values(path).flatMap(operation => operation.tags ?? [])))
  for (const label of ['Authentication','Applications','Environments','Services','Data Sources','Telemetry',
    'Incidents','AI Analysis','AI Investigation','Knowledge Base','Operations']) assert.ok(groups.has(label),label)
  for (const variable of ['Authentication__Oidc__ClientSecret','Telemetry__Seq__ReadKey','Telemetry__Collector__Token']) {
    const secret = process.env[variable]
    assert.ok(!secret || !JSON.stringify(document).includes(secret),'The OpenAPI document contains a configured credential.')
  }

  await admin.goto(base+'/')
  const theme = await admin.locator('html').getAttribute('data-theme')
  const changeTheme = admin.getByRole('button',{name:theme==='dark'?'Use light theme':'Use dark theme',exact:true})
  await changeTheme.click()
  assert.notEqual(await admin.locator('html').getAttribute('data-theme'),theme)
  await admin.getByRole('button',{name:theme==='dark'?'Use dark theme':'Use light theme',exact:true}).click()

  const errors = []
  const recordConsole = message => { if (message.type()==='error') errors.push(message.text()) }
  const recordPageError = failure => errors.push(failure.message)
  admin.on('console',recordConsole)
  admin.on('pageerror',recordPageError)
  try {
    await admin.getByRole('link',{name:'API Documentation',exact:true}).click()
    await admin.waitForURL(base+'/swagger/index.html')
    await admin.getByRole('heading',{name:/^IncidentPrism API\b/}).waitFor()
    assert.equal(await admin.title(),'IncidentPrism API Documentation')
    assert.deepEqual(errors,[])

    const execute = async (method,path,body) => {
      const operation = admin.locator('.opblock')
        .filter({has:admin.locator('.opblock-summary-method',{hasText:new RegExp('^'+method+'$')})})
        .filter({has:admin.locator('.opblock-summary-path[data-path="'+path+'"]')})
      await operation.locator('.opblock-summary-control').click()
      await operation.getByRole('button',{name:'Try it out',exact:true}).click()
      if (body) await operation.locator('textarea').fill(JSON.stringify(body))
      const [response] = await Promise.all([
        admin.waitForResponse(result => new URL(result.url()).pathname===path && result.request().method()===method),
        operation.getByRole('button',{name:'Execute',exact:true}).click(),
      ])
      return response
    }
    const read = await execute('GET','/api/applications')
    assert.equal(read.status(),200)
    assert.ok((await read.json()).some(app=>app.slug==='samples-'+runId))
    const environment = {code:'swagger-'+runId,displayName:'Swagger disposable verification'}
    const raw = await admin.request.post(base+'/api/environments',{data:environment})
    assert.equal(raw.status(),400,'An administrator request without antiforgery must fail.')
    const created = await execute('POST','/api/environments',environment)
    assert.equal(created.status(),201,await created.text())
    assert.equal((await created.json()).code,environment.code)
    assert.deepEqual(errors,[])
    console.log(JSON.stringify({swagger:{document:true,consoleErrors:0,adminGet:200,csrfPost:201,missingCsrf:400,
      viewer:403,anonymous:401,outsideScope:404}}))
  } finally {
    admin.off('console',recordConsole)
    admin.off('pageerror',recordPageError)
  }
}
