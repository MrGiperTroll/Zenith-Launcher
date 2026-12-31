/**
 * Cloudflare Worker for Zenith Launcher:
 *   1. Ely.by OAuth2 token exchange (/token, /refresh)
 *   2. CurseForge REST API v1 reverse proxy (/v1/*)
 *   3. Health probe (/health)
 *
 * All credentials live exclusively in Cloudflare Secrets (never in source code):
 *   ELY_CLIENT_ID        - Ely.by OAuth2 client ID
 *   ELY_CLIENT_SECRET    - Ely.by OAuth2 client secret
 *   CURSEFORGE_API_KEY   - CurseForge x-api-key (fallback aliases: CF_API_KEY, API_KEY)
 */

const UPSTREAM_TOKEN_URL = "https://account.ely.by/api/oauth2/v1/token";
const CURSEFORGE_UPSTREAM_ORIGIN = "https://api.curseforge.com";
const DEFAULT_REDIRECT_URI = "http://localhost:7356/auth/callback";
const REFRESH_SCOPE = "minecraft_server_session account_info offline_access";

const CURSEFORGE_MAX_BODY_BYTES = 65536;
const CURSEFORGE_REQUEST_TIMEOUT_MS = 12000;
const CURSEFORGE_DEFAULT_RATE_LIMIT_MAX = 120;
const CURSEFORGE_DEFAULT_RATE_LIMIT_WINDOW_MS = 60000;
function boundedInteger(value, fallback, min, max) {
	const n = Number(value ?? fallback);
	return Number.isSafeInteger(n) && n >= min && n <= max ? n : fallback;
}

async function quotaResponse(env, service, ip, perIp, globalMax, windowMs) {
	try {
		const binding = env.REQUEST_QUOTA;
		if (!binding) return json(503, { error: "quota_unavailable" });
		const stub = binding.get(binding.idFromName(service));
		const result = await stub.fetch("https://quota.internal/consume", {
			method: "POST",
			body: JSON.stringify({ ip: ip.slice(0, 64), perIp, globalMax, windowMs }),
		});
		if (result.status === 204) return null;
		if (result.status === 429) return json(429, { error: "rate_limited", retry_after_ms: windowMs });
	} catch {
		// Never fall back to unbounded spending when the binding is unavailable.
	}
	return json(503, { error: "quota_unavailable" });
}

export class RequestQuota {
	constructor(state) { this.state = state; }
	async fetch(request) {
		if (request.method !== "POST") return new Response(null, { status: 405 });
		const { ip, perIp, globalMax, windowMs } = await request.json();
		if (typeof ip !== "string" || ip.length > 64 ||
			!Number.isSafeInteger(perIp) || perIp < 1 || perIp > 1000 ||
			!Number.isSafeInteger(globalMax) || globalMax < 1 || globalMax > 1000 ||
			!Number.isSafeInteger(windowMs) || windowMs < 1000 || windowMs > 86400000)
			return new Response(null, { status: 400 });
		// Prefix the key to avoid prototype names. The global bound limits the
		// number of stored IPs, including a distributed abuse attempt.
		const key = "ip:" + ip;
		const allowed = await this.state.storage.transaction(async tx => {
			const start = Math.floor(Date.now() / windowMs) * windowMs;
			let record = await tx.get("window");
			if (!record || record.start !== start || record.windowMs !== windowMs)
				record = { start, windowMs, total: 0, clients: {} };
			const count = record.clients[key] || 0;
			if (record.total >= globalMax || count >= perIp) return false;
			record.total++;
			record.clients[key] = count + 1;
			await tx.put("window", record);
			return true;
		});
		return new Response(null, { status: allowed ? 204 : 429 });
	}
}

function allowedCurseForgeRoute(method, pathname) {
	if (method === "GET" || method === "HEAD")
		return pathname === "/v1/mods/search" || pathname === "/v1/categories" ||
			/^\/v1\/mods\/\d+(?:\/(?:description|files))?$/.test(pathname);
	return method === "POST" && ["/v1/mods", "/v1/mods/files", "/v1/fingerprints/432"].includes(pathname);
}

function validCurseForgeBatch(pathname, data) {
	const field = pathname === "/v1/mods" ? "modIds" :
		pathname === "/v1/mods/files" ? "fileIds" : "fingerprints";
	const list = data[field];
	return Object.keys(data).length === 1 && Array.isArray(list) && list.length > 0 &&
		list.length <= (field === "fingerprints" ? 100 : 50) &&
		list.every(n => Number.isSafeInteger(n) && n >= (field === "fingerprints" ? 0 : 1) &&
			(field !== "fingerprints" || n <= 4294967295));
}

function json(status, body, extraHeaders) {
	return new Response(JSON.stringify(body), {
		status,
		headers: {
			"Content-Type": "application/json; charset=utf-8",
			"Cache-Control": "no-store",
			"Pragma": "no-cache",
			...(extraHeaders || {}),
		},
	});
}

function fieldStr(value, maxLen) {
	return typeof value === "string" && value.length > 0 && value.length <= maxLen ? value : null;
}

function clipStr(value, maxLen) {
	if (typeof value !== "string") return "";
	const trimmed = value.trim();
	return trimmed.length <= maxLen ? trimmed : trimmed.slice(0, maxLen);
}

async function readBoundedBytes(request, maxBytes) {
	const clHeader = request.headers.get("Content-Length");
	if (clHeader !== null && /^\d+$/.test(clHeader.trim())) {
		const declaredLen = Number(clHeader.trim());
		if (Number.isFinite(declaredLen) && declaredLen > maxBytes) {
			return { tooLarge: true, bytes: null };
		}
	}
	if (!request.body) {
		return { tooLarge: false, bytes: new Uint8Array(0) };
	}
	const reader = request.body.getReader();
	const chunks = [];
	let total = 0;
	try {
		while (true) {
			const { done, value } = await reader.read();
			if (done) break;
			if (!value || value.byteLength === 0) continue;
			total += value.byteLength;
			if (total > maxBytes) {
				try { await reader.cancel(); } catch { /* ignore cancel errors */ }
				return { tooLarge: true, bytes: null };
			}
			chunks.push(value);
		}
	} finally {
		reader.releaseLock();
	}
	const merged = new Uint8Array(total);
	let offset = 0;
	for (const chunk of chunks) {
		merged.set(chunk, offset);
		offset += chunk.byteLength;
	}
	return { tooLarge: false, bytes: merged };
}

async function readJsonBody(request, maxBytes = 4096) {
	const ct = (request.headers.get("Content-Type") || "").toLowerCase();
	if (!ct.includes("application/json"))
		throw new Error("content_type_must_be_json");
	const { tooLarge, bytes } = await readBoundedBytes(request, maxBytes);
	if (tooLarge)
		throw new Error("body_too_large");
	if (!bytes || bytes.byteLength === 0)
		throw new Error("empty_body");
	const text = new TextDecoder("utf-8").decode(bytes);
	if (!text) throw new Error("empty_body");
	let parsed;
	try {
		parsed = JSON.parse(text);
	} catch {
		throw new Error("malformed_json");
	}
	if (parsed === null || typeof parsed !== "object" || Array.isArray(parsed))
		throw new Error("malformed_json");
	return parsed;
}

const OAUTH_DEADLINE_MS = 12000;
const OAUTH_RESPONSE_LIMIT = 256 * 1024;
const OAUTH_ERRORS = new Set(["invalid_request", "invalid_client", "invalid_grant", "unauthorized_client", "unsupported_grant_type", "invalid_scope", "access_denied", "server_error", "temporarily_unavailable"]);

async function exchange(params) {
	const controller = new AbortController();
	const timer = setTimeout(() => controller.abort(), OAUTH_DEADLINE_MS);
	try {
		const upstream = await fetch(UPSTREAM_TOKEN_URL, {
			method: "POST",
			headers: { "Content-Type": "application/x-www-form-urlencoded" },
			body: new URLSearchParams(params).toString(),
			// Workers with a pre-2026-12-22 compatibility date reject redirect: "error"
			// before sending the request. Manual mode is supported and lets us fail
			// closed without ever forwarding OAuth credentials to a redirect target.
			redirect: "manual",
			signal: controller.signal,
		});
		if (upstream.status >= 300 && upstream.status < 400)
			return json(502, { error: "invalid_upstream_response" });
		const { tooLarge, bytes } = await readBoundedBytes(upstream, OAUTH_RESPONSE_LIMIT);
		if (tooLarge) {
			controller.abort();
			return json(502, { error: "invalid_upstream_response" });
		}
		const data = JSON.parse(new TextDecoder().decode(bytes));
		// Do not echo arbitrary upstream diagnostics, which can contain request secrets.
		if (!upstream.ok) {
			const error = OAUTH_ERRORS.has(data?.error) ? data.error : "upstream_error";
			return json(upstream.status >= 400 ? upstream.status : 502, { error });
		}
		if (typeof data?.access_token !== "string" || !data.access_token)
			return json(502, { error: "invalid_upstream_response" });
		const result = { access_token: data.access_token };
		for (const key of ["refresh_token", "token_type", "scope"]) {
			if (typeof data[key] === "string") result[key] = data[key];
		}
		if (Number.isSafeInteger(data.expires_in) && data.expires_in >= 0)
			result.expires_in = data.expires_in;
		return json(200, result);
	} catch {
		return controller.signal.aborted
			? json(504, { error: "upstream_timeout" })
			: json(502, { error: "invalid_upstream_response" });
	} finally {
		clearTimeout(timer);
	}
}

function getCurseForgeCacheTtl(method, pathname, hasClientApiKey) {
	if (method !== "GET" || hasClientApiKey) return 0;
	if (pathname === "/v1/mods/search") return 120;
	if (pathname === "/v1/categories") return 900;
	if (/^\/v1\/mods\/\d+\/description$/.test(pathname)) return 900;
	if (/^\/v1\/mods\/\d+\/files$/.test(pathname)) return 300;
	if (/^\/v1\/mods\/\d+$/.test(pathname)) return 300;
	return 0;
}

async function proxyCurseForge(request, url, env, ip) {
	const method = request.method.toUpperCase();
	if (method !== "GET" && method !== "POST" && method !== "HEAD") {
		return json(405, { error: "method_not_allowed" });
	}
	if (request.headers.get("Origin")) {
		return json(403, { error: "forbidden" });
	}

	if (!allowedCurseForgeRoute(method, url.pathname)) return json(404, { error: "not_found" });
	if (url.search.length > 4096) return json(400, { error: "invalid_request" });


	const apiKey = clipStr(
		request.headers.get("x-api-key") || env.CURSEFORGE_API_KEY || env.CF_API_KEY || env.API_KEY,
		512
	);
	if (!apiKey) {
		return json(500, {
			error: "curseforge_not_configured",
			detail: "CURSEFORGE_API_KEY secret is missing.",
		});
	}

	let requestBody = null;
	if (method === "POST") {
		try {
			const body = await readJsonBody(request, CURSEFORGE_MAX_BODY_BYTES);
			if (!validCurseForgeBatch(url.pathname, body)) return json(400, { error: "invalid_request" });
			requestBody = JSON.stringify(body);
		} catch (err) {
			return json(err.message === "body_too_large" ? 413 : 400, { error: "invalid_request" });
		}
	}
	const limit = await quotaResponse(env, "curseforge", ip,
		boundedInteger(env.CF_RATE_LIMIT_MAX, CURSEFORGE_DEFAULT_RATE_LIMIT_MAX, 1, 1000),
		boundedInteger(env.CF_GLOBAL_RATE_LIMIT_MAX, 1000, 1, 1000),
		boundedInteger(env.CF_RATE_LIMIT_WINDOW_MS || env.RATE_LIMIT_WINDOW_MS, CURSEFORGE_DEFAULT_RATE_LIMIT_WINDOW_MS, 1000, 86400000));
	if (limit) return limit;

	const upstreamUrl = CURSEFORGE_UPSTREAM_ORIGIN + url.pathname + url.search;
	const headers = new Headers();
	headers.set("Accept", "application/json");
	headers.set("x-api-key", apiKey);
	const incomingCt = request.headers.get("Content-Type");
	if (incomingCt && method !== "GET" && method !== "HEAD") {
		headers.set("Content-Type", incomingCt);
	}

	const hasClientApiKey = Boolean(request.headers.get("x-api-key"));
	const cacheTtl = getCurseForgeCacheTtl(method, url.pathname, hasClientApiKey);

	const controller = new AbortController();
	const timer = setTimeout(() => controller.abort(), CURSEFORGE_REQUEST_TIMEOUT_MS);
	try {
		const init = {
			method,
			headers,
			redirect: "manual",
			signal: controller.signal,
		};
		if (cacheTtl > 0) {
			init.cf = { cacheTtl, cacheEverything: true };
		}
		if (requestBody !== null) {
			init.body = requestBody;
		}
		const upstream = await fetch(upstreamUrl, init);
		const respHeaders = new Headers();
		if (upstream.status >= 400)
			return json(upstream.status, { error: "curseforge_upstream_error" });
		if (upstream.status >= 300 && upstream.status < 400) {
			const rawLocation = upstream.headers.get("Location");
			if (rawLocation) {
				let locUrl;
				try {
					locUrl = new URL(rawLocation, upstreamUrl);
				} catch {
					return json(502, { error: "unsafe_upstream_redirect" });
				}
				if (locUrl.protocol !== "https:" || locUrl.username || locUrl.password) {
					return json(502, { error: "unsafe_upstream_redirect" });
				}
				respHeaders.set("Location", locUrl.toString());
			}
		}
		const respCt = upstream.headers.get("Content-Type");
		if (respCt) respHeaders.set("Content-Type", respCt);
		const respEtag = upstream.headers.get("ETag");
		if (respEtag) respHeaders.set("ETag", respEtag);
		const respCc = upstream.headers.get("Cache-Control");
		if (cacheTtl > 0 && upstream.ok) {
			respHeaders.set("Cache-Control", `public, max-age=${cacheTtl}`);
		} else if (respCc) {
			respHeaders.set("Cache-Control", respCc);
		}

		return new Response(method === "HEAD" ? null : upstream.body, {
			status: upstream.status,
			headers: respHeaders,
		});
	} catch (err) {
		const isTimeout = err && err.name === "AbortError";
		return json(isTimeout ? 504 : 502, {
			error: isTimeout ? "upstream_timeout" : "upstream_unreachable",
		});
	} finally {
		clearTimeout(timer);
	}
}

export default {
	async fetch(request, env, ctx) {
		const ip = request.headers.get("CF-Connecting-IP") || "unknown";

		const url = new URL(request.url);
		const path = url.pathname.replace(/\/+$/, "");

		if (path === "/health") return json(200, { status: "ok" });

		if (path === "/v1" || path.startsWith("/v1/")) {
			return proxyCurseForge(request, url, env, ip);
		}

		if (path !== "/token" && path !== "/refresh") return json(404, { error: "not_found" });
		if (request.method !== "POST") return json(405, { error: "method_not_allowed" });

		// Reject calls from browsers that set an Origin header.
		if (request.headers.get("Origin")) return json(403, { error: "forbidden" });

		const limit = await quotaResponse(env, "oauth", ip,
			boundedInteger(env.RATE_LIMIT_MAX, 30, 1, 1000),
			boundedInteger(env.OAUTH_GLOBAL_RATE_LIMIT_MAX, 300, 1, 1000),
			boundedInteger(env.RATE_LIMIT_WINDOW_MS, 60000, 1000, 86400000));
		if (limit) return limit;

		// Secrets live exclusively in the Worker's environment.
		const clientId = env.ELY_CLIENT_ID;
		const clientSecret = env.ELY_CLIENT_SECRET;

		// If either secret is missing, return a clear 500 instead of crashing.
		if (!clientId || !clientSecret)
			return json(500, {
				error: "worker_not_configured",
				detail: "ELY_CLIENT_ID / ELY_CLIENT_SECRET secrets are missing.",
			});

		let bodyParams;
		try {
			bodyParams = await readJsonBody(request, 16384);
		} catch (e) {
			return json(400, { error: "invalid_request", detail: e.message });
		}

		const redirectUri = fieldStr(bodyParams.redirect_uri, 512) ?? DEFAULT_REDIRECT_URI;
		const allowedRedirect = env.ALLOWED_REDIRECT_URI || DEFAULT_REDIRECT_URI;
		if (redirectUri !== allowedRedirect)
			return json(403, { error: "redirect_uri_not_allowed" });

		if (path === "/token") {
			const code = fieldStr(bodyParams.code, 8192);
			if (!code) return json(400, { error: "invalid_request", detail: "missing or invalid 'code'" });
			return exchange({
				grant_type: "authorization_code",
				client_id: clientId,
				client_secret: clientSecret,
				redirect_uri: redirectUri,
				code,
			});
		}

		if (path === "/refresh") {
			const refreshToken = fieldStr(bodyParams.refresh_token, 8192);
			if (!refreshToken)
				return json(400, { error: "invalid_request", detail: "missing or invalid 'refresh_token'" });
			return exchange({
				grant_type: "refresh_token",
				client_id: clientId,
				client_secret: clientSecret,
				scope: REFRESH_SCOPE,
				refresh_token: refreshToken,
			});
		}

		return json(404, { error: "not_found" });
	},
};
