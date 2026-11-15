'use strict';

SwaggerUIBundle({
  url: '/openapi/v1.json',
  dom_id: '#swagger-ui',
  docExpansion: 'list',
  filter: true,
  validatorUrl: null,
  persistAuthorization: false,
  showMutatedRequest: false,
  presets: [SwaggerUIBundle.presets.apis],
  requestInterceptor: async request => {
    const target = new URL(request.url, window.location.origin);
    if (target.origin !== window.location.origin) {
      throw new Error('Swagger requests must use the IncidentPrism origin.');
    }
    if (target.pathname === '/auth/login' || target.pathname === '/auth/logout') {
      throw new Error('Use the IncidentPrism console to sign in or out through Keycloak.');
    }

    request.credentials = 'same-origin';
    const method = (request.method ?? 'GET').toUpperCase();
    if (['GET', 'HEAD', 'OPTIONS'].includes(method)) return request;
    if (method === 'POST' && /^\/api\/scopes\/\d+\/services\/?$/i.test(target.pathname)) {
      throw new Error('Register services in Telemetry to receive their one-time producer credential.');
    }
    if (!target.pathname.startsWith('/api/')) {
      throw new Error('This endpoint does not accept browser session writes.');
    }

    const response = await fetch('/auth/session', {
      credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' }
    });
    const session = response.ok ? await response.json() : null;
    if (!session?.apiDocumentationAvailable || !session.csrfToken) {
      throw new Error('Sign in to IncidentPrism as an administrator and retry.');
    }
    return { ...request, redirect: 'error', headers: { ...request.headers, 'X-CSRF-TOKEN': session.csrfToken } };
  }
});
