# Cloudflare Worker Deployment & AI Crash Doctor Secrets

This Worker serves:

- `GET /health` - liveness probe (`{"status":"ok"}`)
- `POST /token`, `POST /refresh` - Ely.by OAuth2 exchange
- `GET|POST /v1/*` - CurseForge REST API v1 reverse proxy
- `GET /ai/status` - AI pool availability check (`{"available":true|false}`)
- `POST /ai/diagnose` - multi-provider AI crash diagnosis proxy (returns `503 {"available":false}` when disabled or all providers fail)

## Required Secrets (Workers -> Settings -> Variables and Secrets)

Never place real API keys in `worker.js`, `wrangler.toml`, or any committed file. Configure secrets via Cloudflare Dashboard or Wrangler CLI:

| Secret Name | Purpose | Example Value |
| --- | --- | --- |
| `CURSEFORGE_API_KEY` | CurseForge API v1 `x-api-key` | Your CurseForge Developer Console key |
| `ELY_CLIENT_ID` | Ely.by OAuth2 client ID | Your Ely.by application client ID |
| `ELY_CLIENT_SECRET` | Ely.by OAuth2 client secret | Your Ely.by application client secret |
| `AI_ENABLED` | Manual AI switch (`"true"` or `"false"`) | `"true"` |
| `AI_PROVIDERS_JSON` | Ordered JSON array of OpenAI-compatible chat endpoints | See format below |

### `AI_PROVIDERS_JSON` Format

Providers are tried sequentially. Any provider returning `401`, `403`, `429`, `5xx`, or timing out (~15s) is marked unhealthy in the Worker isolate cache for 5 minutes and traffic fails over immediately to the next entry.

```json
[
  {
    "baseUrl": "https://api.example-provider-1.com/v1",
    "apiKey": "sk-replace-with-real-key-1",
    "model": "gpt-4.1-mini"
  },
  {
    "baseUrl": "https://api.example-provider-2.com/v1",
    "apiKey": "sk-replace-with-real-key-2",
    "model": "deepseek-chat"
  }
]
```

## Test and configure quotas

From the repository root, run `node --test deploy/cloudflare-worker/worker.test.mjs` with Node.js 22. This suite does not require production credentials or deploy a Worker.

Before rollout, configure the `REQUEST_QUOTA` Durable Object binding and apply the SQLite class migration `v1-request-quota` for `RequestQuota` from [wrangler.toml](wrangler.toml). The public API is not authenticated by the launcher binary. Per-client and service-wide limits bound how much upstream quota callers can consume; they are not proof of the caller's identity.

| Service | Default per IP | Default across callers | Global setting |
| --- | --- | --- | --- |
| CurseForge | 120/min | 1,000/min | `CF_GLOBAL_RATE_LIMIT_MAX` |
| AI diagnosis | 10/hour | 120/hour | `AI_GLOBAL_RATE_LIMIT_MAX` |
| OAuth | 30/min | 300/min | `OAUTH_GLOBAL_RATE_LIMIT_MAX` |

Metered routes return 429 when a limit is reached and 503 if the quota binding is unavailable. Configure AI providers with an HTTPS hostname, not a raw IP or a URL with user information or a query string. Requests do not follow provider redirects.

## Deploy

From `ZenithLauncher/deploy/cloudflare-worker`:

```powershell
npx wrangler login
npx wrangler secret put CURSEFORGE_API_KEY
npx wrangler secret put ELY_CLIENT_ID
npx wrangler secret put ELY_CLIENT_SECRET
npx wrangler secret put AI_ENABLED
npx wrangler secret put AI_PROVIDERS_JSON
npx wrangler deploy
```

## Quick Verification

```powershell
curl https://cf-curseforge-proxy.elijahsydorenko.workers.dev/health
curl https://cf-curseforge-proxy.elijahsydorenko.workers.dev/ai/status
```
