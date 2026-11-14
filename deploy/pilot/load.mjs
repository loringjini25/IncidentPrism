import assert from 'node:assert/strict'
import { performance } from 'node:perf_hooks'
import { randomBytes } from 'node:crypto'
import { setTimeout as delay } from 'node:timers/promises'
import { readFileSync } from 'node:fs'

const base = new URL(process.env.OPSPILOT_LOAD_ORIGIN ?? 'http://127.0.0.1:5080')
assert.ok(['127.0.0.1', 'localhost', '[::1]'].includes(base.hostname) && !base.username && !base.password,
  'The pilot harness accepts only loopback origins.')
assert.equal(process.env.OPSPILOT_SYNTHETIC_LOAD, 'yes', 'Set OPSPILOT_SYNTHETIC_LOAD=yes for a disposable deployment.')
const rate = Number(process.env.OPSPILOT_LOAD_RATE ?? 25)
const seconds = Number(process.env.OPSPILOT_LOAD_SECONDS ?? 300)
assert.ok([25, 100].includes(rate) && Number.isInteger(seconds) && seconds >= 5 && seconds <= 300)
const fixture = JSON.parse(readFileSync(process.env.OPSPILOT_LOAD_FIXTURE, 'utf8'))
const browser = new URL(fixture.browserOrigin ?? base)
assert.ok(['127.0.0.1', 'localhost', '[::1]'].includes(browser.hostname) && !browser.username && !browser.password)
assert.ok(fixture.producers.length === 10 && new Set(fixture.producers.map(item => item.scope)).size === 10)
assert.ok(fixture.producers.every(item => /^[a-f\d]{64}$/i.test(item.token) && Number.isSafeInteger(item.scope)))
assert.ok(fixture.operators.length === 20 && fixture.operators.every(item => item.cookie && item.paths.length > 0 &&
  item.paths.every(path => /^\/api\/scopes\/\d+\//.test(path))))
const histories = new Map()
const accepted = new Map()
const rejected = {}
const traces = []
const sampleStart = []
const request = (origin, path, options) => fetch(new URL(path, origin), {
  ...options, redirect: 'error', signal: AbortSignal.timeout(5000),
})
const cookie = operator => fixture.cookieFile ? readFileSync(fixture.cookieFile, 'utf8') : operator.cookie

function varint(number) {
  const output = []
  for (let remaining = BigInt(number); remaining > 127n; remaining >>= 7n)
    output.push(Number(remaining & 127n) | 128)
  let last = BigInt(number)
  while (last > 127n) last >>= 7n
  output.push(Number(last))
  return Buffer.from(output)
}
function bytes(field, value) {
  return Buffer.concat([varint(field * 8 + 2), varint(value.length), value])
}
function payload(ids) {
  const records = ids.map(id => {
    const stamp = Buffer.alloc(9)
    stamp[0] = 9
    stamp.writeBigUInt64LE(BigInt(Date.now()) * 1000000n, 1)
    return bytes(2, Buffer.concat([stamp, Buffer.from([16, 9]), bytes(9, Buffer.from(id, 'hex'))]))
  })
  return bytes(1, bytes(2, Buffer.concat(records)))
}

const start = performance.now()
const end = start + seconds * 1000
const operators = fixture.operators.map(async operator => {
  let index = 0
  while (performance.now() < end) {
    const path = operator.paths[index++ % operator.paths.length]
    const before = performance.now()
    let status = 0
    try {
      const result = await request(browser, path, { headers: { Cookie: cookie(operator) } })
      status = result.status
      await result.arrayBuffer()
    } catch { /* Record transport failure as zero. */ }
    const key = path.split('?')[0].replace(/\d+/g, ':id')
    if (!histories.has(key)) histories.set(key, [])
    histories.get(key).push({ ms: performance.now() - before, status })
    await delay(400)
  }
})
for (let second = 0; second < seconds; second++) {
  const pending = fixture.producers.map(async (producer, idx) => {
    const n = Math.floor(rate / 10) + ((idx + second) % 10 < rate % 10 ? 1 : 0)
    const ids = Array.from({ length: n }, () => randomBytes(16).toString('hex'))
    let status = 0
    try {
      const response = await request(base, '/otlp/v1/logs', { method: 'POST', headers: {
        Authorization: 'Bearer ' + producer.token, 'Content-Type': 'application/x-protobuf',
      }, body: payload(ids) })
      status = response.status
      await response.arrayBuffer()
    } catch { /* Record transport failure as zero. */ }
    if (status === 200) {
      accepted.set(producer.scope, (accepted.get(producer.scope) ?? 0) + n)
      const record = { scope: producer.scope, trace: ids[0], acceptedAt: Date.now() }
      traces.push(record)
      if (second === 0) sampleStart.push(record)
    } else rejected[status] = (rejected[status] ?? 0) + 1
  })
  await Promise.all(pending)
  await delay(Math.max(0, start + (second + 1) * 1000 - performance.now()))
}
await Promise.all(operators)
const sample = []
const probes = [...sampleStart, ...traces.slice(-20)]
const baseline = await pollSamples(probes)
await delay(1500)
const retry = await pollSamples(baseline)
const sampleFailures = {}
for (const item of retry) sampleFailures[item.status] = (sampleFailures[item.status] ?? 0) + 1
function summary(rows) {
  const sorted = rows.map(item => item.ms).sort((a, b) => a - b)
  const percentile = fraction => Math.round(sorted[Math.ceil(sorted.length * fraction) - 1])
  const errors = {}
  for (const row of rows) if (row.status < 200 || row.status >= 300) errors[row.status] = (errors[row.status] ?? 0) + 1
  return { requests: rows.length, errors,
    p50: percentile(.5), p95: percentile(.95), p99: percentile(.99) }
}

async function pollSamples(entries) {
  const missing = []
  for (const item of entries) {
    const operator = fixture.operators.find(account => account.paths.some(path => path.startsWith('/api/scopes/' + item.scope + '/')))
    if (!operator) continue
    try {
      const response = await request(browser, '/api/scopes/' + item.scope + '/logs?limit=1&traceId=' + item.trace,
        { headers: { Cookie: cookie(operator) } })
      if (response.ok && (await response.json()).items.length) sample.push(Date.now() - item.acceptedAt)
      else missing.push({ ...item, status: response.status })
    } catch { missing.push({ ...item, status: 0 }) }
  }
  return missing
}
const acceptedRecords = [...accepted.values()].reduce((a, b) => a + b, 0)
const operations = Object.fromEntries([...histories].map(([path, rows]) => [path, summary(rows)]))
const incidentReadTargets = ['/incidents', '/incidents/dashboard', '/incidents/:id']
const incidentReadTargetMet = incidentReadTargets.every(suffix =>
  Object.entries(operations).some(([path, result]) => path.endsWith(suffix) && result.p95 < 2000))
console.log(JSON.stringify({ generatedRecords: rate * seconds, generatedRequests: seconds * 10,
  acceptedRequests: traces.length, acceptedRecords, rejected,
  sampledQueryable: sample.length, attemptedSample: probes.length, sampleFailures,
  sampleAgeAtReadMs: sample, elapsedMs: Math.round(performance.now() - start),
  operations, incidentReadTargetMet,
  driverPeakRssBytes: process.resourceUsage().maxRSS * 1024 }, null, 2))
if (acceptedRecords !== rate * seconds || sample.length !== probes.length || !incidentReadTargetMet ||
    Object.values(operations).some(result => Object.keys(result.errors).length > 0)) {
  process.exitCode = 1
}
