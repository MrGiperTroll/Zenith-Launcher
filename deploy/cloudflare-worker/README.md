# Cloudflare Worker Deployment

This Worker serves:

- `GET /health` - liveness probe (`{"status":"ok"}`)
- `POST /token`, `POST /refresh` - Ely.by OAuth2 exchange
- `GET|POST /v1/*` - CurseForge REST API v1 reverse proxy

## Required Secrets (Workers -> Settings -> Variables and Secrets)

Never place real API keys in `worker.js`, `wrangler.toml`, or any committed file. Configure secrets via Cloudflare Dashboard or Wrangler CLI:

| Secret Name | Purpose | Example Value |
| --- | --- | --- |
| `CURSEFORGE_API_KEY` | CurseForge API v1 `x-api-key` | Your CurseForge Developer Console key |
| `ELY_CLIENT_ID` | Ely.by OAuth2 client ID | Your Ely.by application client ID |
| `ELY_CLIENT_SECRET` | Ely.by OAuth2 client secret | Your Ely.by application client secret |

## Test and configure quotas

From the repository root, run `node --test deploy/cloudflare-worker/worker.test.mjs` with Node.js 22. This suite does not require production credentials or deploy a Worker.

Before rollout, configure the `REQUEST_QUOTA` Durable Object binding and apply the SQLite class migration `v1-request-quota` for `RequestQuota` from [wrangler.toml](wrangler.toml). The public API is not authenticated by the launcher binary. Per-client and service-wide limits bound how much upstream quota callers can consume; they are not proof of the caller's identity.

| Service | Default per IP | Default across callers | Global setting |
| --- | --- | --- | --- |
| CurseForge | 120/min | 1,000/min | `CF_GLOBAL_RATE_LIMIT_MAX` |
| OAuth | 30/min | 300/min | `OAUTH_GLOBAL_RATE_LIMIT_MAX` |

Metered routes return 429 when a limit is reached and 503 if the quota binding is unavailable.

## Deploy

From `ZenithLauncher/deploy/cloudflare-worker`:

```powershell
npx wrangler login
npx wrangler secret put CURSEFORGE_API_KEY
npx wrangler secret put ELY_CLIENT_ID
npx wrangler secret put ELY_CLIENT_SECRET
npx wrangler deploy
```

## Quick Verification

```powershell
curl https://cf-curseforge-proxy.elijahsydorenko.workers.dev/health
```
