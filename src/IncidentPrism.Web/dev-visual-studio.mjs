import { accessSync, constants, readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'

const version = readFileSync(new URL('./.node-version', import.meta.url), 'utf8').trim()
if (process.versions.node !== version) {
  throw new Error('Run the IncidentPrism Web launch profile with the project-local Node ' + version + '.')
}

const tls = new URL('../../artifacts/https/', import.meta.url)
for (const [variable, filename] of Object.entries({
  OPSPILOT_VITE_TLS_CERT: 'localhost.pem',
  OPSPILOT_VITE_TLS_KEY: 'localhost.key',
})) {
  const file = fileURLToPath(new URL(filename, tls))
  try { accessSync(file, constants.R_OK) }
  catch { throw new Error('Run deploy/local/setup-local.ps1 to prepare the trusted HTTPS certificate and key.') }
  process.env[variable] = file
}

const { createServer } = await import('vite')
const server = await createServer({ server: { open: 'https://localhost:5173' } })
await server.listen()
server.printUrls()
server.openBrowser()
