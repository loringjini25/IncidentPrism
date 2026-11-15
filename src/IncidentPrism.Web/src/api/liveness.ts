export const livenessPath = '/health/live'

export async function checkApiLiveness(signal: AbortSignal) {
  const response = await fetch(livenessPath, {
    signal: AbortSignal.any([signal, AbortSignal.timeout(5000)]),
    headers: { Accept: 'application/json' },
    cache: 'no-store',
  })

  if (!response.ok) {
    throw new Error(`Liveness endpoint returned HTTP ${response.status}.`)
  }

  const body: unknown = await response.json()
  if (typeof body !== 'object' || body === null || !('status' in body) || body.status !== 'Healthy') {
    throw new Error('Unexpected liveness response.')
  }
}
