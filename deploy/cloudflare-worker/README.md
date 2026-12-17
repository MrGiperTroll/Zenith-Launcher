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
