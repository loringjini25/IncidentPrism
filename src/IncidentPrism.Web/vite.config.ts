import tailwindcss from '@tailwindcss/vite'
import { readFileSync } from 'node:fs'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

const tlsKey = process.env.OPSPILOT_VITE_TLS_KEY
const tlsCert = process.env.OPSPILOT_VITE_TLS_CERT
if (Boolean(tlsKey) !== Boolean(tlsCert)) {
  throw new Error('Set both OPSPILOT_VITE_TLS_KEY and OPSPILOT_VITE_TLS_CERT to enable HTTPS.')
}

const api = { target: 'http://127.0.0.1:5080', xfwd: true }

export default defineConfig({
  plugins: [react(), tailwindcss()],
  server: {
    host: '127.0.0.1',
    port: 5173,
    strictPort: true,
    https: tlsKey && tlsCert ? { key: readFileSync(tlsKey), cert: readFileSync(tlsCert) } : undefined,
    proxy: {
      '/health/': 'http://127.0.0.1:5080',
      '/openapi/': api,
      '/swagger': api,
      '/api/': api,
      '/auth/': api,
      '/signin-oidc': api,
      '/signout-oidc': api,
      '/signout-callback-oidc': api,
    },
  },
})
