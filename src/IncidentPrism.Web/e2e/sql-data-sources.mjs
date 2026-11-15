import assert from 'node:assert/strict'

export async function verifySqlDataSources({admin, viewer, base, scope, otherScope, fragment, application,
  association, upstream, http, waitFor, capture, append}) {
  await admin.setViewportSize({width:1440,height:960})
  await admin.getByRole('link', {name:'Data Sources',exact:true}).click()
  await http(viewer,'GET','/api/data-sources/profiles',undefined,403)
  assert.equal(await viewer.getByRole('link',{name:'Data Sources',exact:true}).count(),0)
  const sourceList = scope+'/sql-logs'
  const sqlIncidents = scope+'/incidents?rule=4'
  const register = async ({profile, table, name, identifier, timestamp, severity, historical, event, message}) => {
    await admin.getByLabel('Connector type').selectOption('sql')
    await admin.getByLabel('Connection profile').selectOption(profile)
    const [connection] = await Promise.all([
      admin.waitForResponse(response=>response.url().endsWith('/profiles/'+profile+'/test')),
      admin.getByRole('button',{name:'Test connection',exact:true}).click(),
    ])
    assert.equal(connection.status(),204,await connection.text())
    await admin.getByRole('combobox',{name:'Table',exact:true}).selectOption({label:table})
    await admin.getByText('Column metadata',{exact:true}).click()
    await admin.getByText(identifier+' · int · increasing identity · unique key',{exact:true}).waitFor()
    await admin.getByLabel('Record identifier').selectOption(identifier)
    await admin.getByLabel('Timestamp column').selectOption(timestamp)
    await admin.getByLabel('Severity column').selectOption(severity)
    if (event) {
      await admin.getByRole('combobox',{name:'Event column',exact:true}).selectOption(event)
      await admin.getByRole('combobox',{name:'Message column (content withheld)',exact:true}).selectOption(message)
      await admin.getByLabel('Information values').fill('Routine')
      await admin.getByLabel('Error values').fill('Urgent')
      await admin.getByLabel('Approved event aliases').fill('started=Started service')
    }
    await admin.getByRole('button',{name:'Preview sanitized records'}).click()
    await admin.getByRole('heading',{name:'Sanitized preview'}).waitFor()
    if (historical) await admin.getByText(historical).waitFor()
    assert.equal(await admin.getByText('private browser fixture',{exact:false}).count(),0)
    await admin.getByLabel('Source name').fill(name)
    await admin.getByRole('combobox',{name:'Application',exact:true}).selectOption(String(application.applicationId))
    await admin.getByRole('combobox',{name:'Environment',exact:true}).selectOption(String(association.applicationEnvironmentId))
    await admin.getByRole('combobox',{name:'Monitored service',exact:true}).selectOption(String(upstream.service.serviceRegistrationId))
    await admin.getByLabel('Source time zone').fill('UTC')
    await admin.getByLabel('Poll interval (seconds)').fill('5')
    await admin.getByLabel('Error threshold').fill('1')
    if (profile==='legacy') await admin.getByLabel('Detect application log errors').uncheck()
    await admin.getByRole('button',{name:'Save source',exact:true}).click()
    const item=admin.locator('li').filter({has:admin.getByText(name,{exact:true})})
    await item.getByRole('button',{name:'Enable monitoring',exact:true}).click()
    await item.getByRole('button',{name:'Disable monitoring',exact:true}).waitFor()
    return (await http(admin,'GET',sourceList)).find(source=>source.name===name)
  }
  const first=await register({profile:'legacy',table:'dbo.Logs',name:'Read-only SL_New', identifier:'LogId',
    timestamp:'LoggedOnDate',severity:'Level'})
  const second=await register({profile:'browser',table:'dbo.ActivityEvents',name:'Synthetic activity stream',
    identifier:'RecordNumber',timestamp:'OccurredAt',severity:'Priority',event:'EventCode',message:'PrivateMessage',
    historical:/2026-01-01T12:00:00\.1234567.*Started service/})
  const sources=await waitFor(async()=>{
    const items=await http(admin,'GET',sourceList)
    return items.length===2 && items.every(item=>item.status==='Monitoring') ? items : null
  })
  assert.ok(sources[0].baselineLogId>0)
  assert.equal(sources[1].baselineLogId,1)
  const historical=await http(admin,'GET',sourceList+'/'+first.id+'/logs?level=Error')
  assert.ok(historical.items.length>0 && historical.items.every(row=>row.level===2))
  const fixtureHistory=await http(admin,'GET',sourceList+'/'+second.id+'/logs?level=Information')
  assert.equal(fixtureHistory.items[0].loggedOnDate,'2026-01-01T12:00:00.1234567')
  await http(admin,'GET',otherScope+'/sql-logs/'+second.id+'/logs/1',undefined,404)
  await http(viewer,'GET',sourceList+'/'+second.id+'/logs/1',undefined,404)
  assert.equal((await http(admin,'GET',sqlIncidents)).items.filter(item=>item.rule===4).length,0)
  await admin.getByRole('button',{name:'Refresh sources',exact:true}).click()
  await admin.getByText('Synthetic activity stream',{exact:true}).waitFor()
  await capture(admin.locator('section.registry-panel').filter({
    has:admin.getByRole('heading',{name:'Registered sources',exact:true}),
  }),'data-sources')
  await admin.setViewportSize({width:390,height:844})
  const mobileOverflow=await admin.evaluate(()=>document.documentElement.scrollWidth>window.innerWidth &&
    [...document.querySelectorAll('main *')].filter(node=>node.getBoundingClientRect().right>window.innerWidth)
      .slice(0,10).map(node=>node.tagName+'.'+node.className))
  assert.equal(mobileOverflow,false,'mobile data sources overflow '+JSON.stringify(mobileOverflow))
  await admin.setViewportSize({width:1440,height:960})
  append()
  const incident=await waitFor(async()=>{
    const results=await http(admin,'GET',sqlIncidents)
    return results.items.find(item=>item.rule===4)
  })
  const path=scope+'/incidents/'+incident.id
  const evidence=(await http(admin,'GET',path+'/evidence')).items
  assert.equal(evidence.length,1)
  assert.equal(evidence[0].sourceId,'sql-log-'+second.id+'-2')
  await admin.goto(base+'/#incidents/'+incident.id+fragment)
  const panel=admin.getByRole('region',{name:'AI Analysis'})
  await panel.getByRole('button',{name:'Analyze with AI',exact:true}).click()
  await panel.getByRole('heading',{name:'Observed facts',exact:true}).waitFor()
  await panel.getByRole('link',{name:'Open cited log',exact:true}).click()
  await admin.getByRole('heading',{name:'SQL Log #2',exact:true}).waitFor()
  assert.equal(await admin.getByRole('combobox',{name:'SQL source',exact:true}).inputValue(),String(second.id))
  assert.equal(await admin.getByText('private browser fixture',{exact:false}).count(),0)
  console.log(JSON.stringify({sqlSources:{registered:2,legacyBaseline:sources[0].baselineLogId,syntheticBaseline:1,
    liveCheckpoint:2,evidence:evidence[0].sourceId,fixtureAnalysis:'passed'}}))

  return async () => {
    const items=await http(admin,'GET',sourceList)
    assert.equal(items.find(item=>item.id===first.id).baselineLogId,sources[0].baselineLogId)
    assert.equal(items.find(item=>item.id===second.id).lastProcessedLogId,2)
    const investigation=await http(admin,'POST',path+'/analysis',{idempotencyKey:crypto.randomUUID(),investigation:true},202)
    await waitFor(async()=> (await http(admin,'GET',path+'/analysis/'+investigation.id)).status===2)
    const report=await http(admin,'GET',path+'/analysis/'+investigation.id+'/report')
    assert.match(JSON.stringify(report),/authorized SQL source window/)
    assert.doesNotMatch(JSON.stringify(report),/private browser fixture/)
  }
}
