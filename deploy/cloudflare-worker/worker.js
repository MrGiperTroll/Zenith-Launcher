/**
 * Cloudflare Worker for Zenith Launcher:
 *   1. Ely.by OAuth2 token exchange (/token, /refresh)
 *   2. CurseForge REST API v1 reverse proxy (/v1/*)
 *   3. Multi-provider AI Crash Doctor proxy (/ai/status, /ai/diagnose)
 *   4. Health probe (/health)
 *
 * All credentials live exclusively in Cloudflare Secrets (never in source code):
 *   ELY_CLIENT_ID        - Ely.by OAuth2 client ID
 *   ELY_CLIENT_SECRET    - Ely.by OAuth2 client secret
 *   CURSEFORGE_API_KEY   - CurseForge x-api-key (fallback aliases: CF_API_KEY, API_KEY)
 *   AI_ENABLED           - "true" or "false" kill switch for AI diagnostics
 *   AI_PROVIDERS_JSON    - JSON array: [{ "baseUrl": "https://.../v1", "apiKey": "sk-...", "model": "..." }]
 */

const UPSTREAM_TOKEN_URL = "https://account.ely.by/api/oauth2/v1/token";
const CURSEFORGE_UPSTREAM_ORIGIN = "https://api.curseforge.com";
const DEFAULT_REDIRECT_URI = "http://localhost:7356/auth/callback";
const REFRESH_SCOPE = "minecraft_server_session account_info offline_access";

const AI_MAX_LOG_BYTES = 8192;
const AI_MAX_MODS = 400;
const AI_MAX_BODY_BYTES = 65536;
const AI_REQUEST_TIMEOUT_MS = 30000;
const CURSEFORGE_MAX_BODY_BYTES = 65536;
const CURSEFORGE_REQUEST_TIMEOUT_MS = 12000;
const CURSEFORGE_DEFAULT_RATE_LIMIT_MAX = 120;
const CURSEFORGE_DEFAULT_RATE_LIMIT_WINDOW_MS = 60000;
const AI_PROVIDER_COOLDOWN_MS = 5 * 60 * 1000;
const AI_DEFAULT_RATE_LIMIT_MAX = 10;
const AI_DEFAULT_RATE_LIMIT_WINDOW_MS = 60 * 60 * 1000;

const SUPPORTED_LOCALES = new Map([
	["en", "English"],
	["ru", "Russian"],
	["uk", "Ukrainian"],
	["tr", "Turkish"],
	["de", "German"],
	["fr", "French"],
]);

const ALLOWED_AI_ACTION_TYPES = new Set([
	"install_mod",
	"update_mod",
	"disable_mod",
	"update_loader",
	"change_java",
	"change_ram",
]);

const ALLOWED_LOADERS = new Set(["vanilla", "fabric", "forge", "neoforge", "quilt"]);

// Neutral Minecraft-only system prompt (no launcher, plugin, or backend references).
const AI_SYSTEM_PROMPT = [
	"You are an experienced Minecraft crash and mod compatibility analyst.",
	"Analyze the provided Minecraft crash data (game version, mod loader, Java major version, RAM allocation, exit code, mod list, and log tail).",
	"Return STRICT JSON ONLY with no markdown fences, matching this exact schema:",
	"{",
	'  "summary": "Concise root-cause diagnosis and concrete fix steps in the requested player language.",',
	'  "confidence": "high|medium|low",',
	'  "actions": [',
	"    {",
	'      "type": "install_mod|update_mod|disable_mod|update_loader|change_java|change_ram",',
	'      "modId": "optional mod slug or id",',
	'      "versionRange": "optional semver/range if needed",',
	'      "loader": "optional fabric|forge|neoforge|quilt",',
	'      "minVersion": "optional loader version",',
	'      "javaMajor": 21,',
	'      "ramMb": 6144,',
	'      "label": "short action button text in player language",',
	'      "reason": "short 1-sentence reason in player language"',
	"    }",
	"  ]",
	"}",
	"Rules:",
	"- Only suggest actions directly supported by evidence in the crash data.",
	"- Never invent mod IDs; use mod IDs/filenames from the log or mod list when targeting an existing mod.",
	"- Prefer at most 4 high-signal actions ordered from safest/most likely fix first.",
	"- If the root cause cannot be determined reliably, return an empty actions array and set confidence to \"low\".",
].join("\n");

// Provider health is best-effort, but charged traffic is governed by a single
// durable, transactional quota object, not by per-isolate counters.
const providerCooldowns = new Map();
const providerWireApis = new Map();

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

async function exchange(params) {
	const upstream = await fetch(UPSTREAM_TOKEN_URL, {
		method: "POST",
		headers: { "Content-Type": "application/x-www-form-urlencoded" },
		body: new URLSearchParams(params).toString(),
		redirect: "error",
	});
	const body = await upstream.text();
	return new Response(body, {
		status: upstream.status,
		headers: { "Content-Type": "application/json; charset=utf-8" },
	});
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

function parseAiProviders(env) {
	if (String(env.AI_ENABLED || "").trim().toLowerCase() !== "true") {
		return [];
	}
	const raw = env.AI_PROVIDERS_JSON;
	if (typeof raw !== "string" || !raw.trim()) {
		return [];
	}
	let list;
	try {
		list = JSON.parse(raw);
	} catch {
		return [];
	}
	if (!Array.isArray(list)) {
		return [];
	}

	const providers = [];
	for (let i = 0; i < list.length && providers.length < 8; i++) {
		const entry = list[i];
		if (!entry || typeof entry !== "object") continue;
		const rawBaseUrl = typeof entry.baseUrl === "string" ? entry.baseUrl.trim() : "";
		const apiKey = typeof entry.apiKey === "string" ? entry.apiKey.trim() : "";
		const model = typeof entry.model === "string" ? entry.model.trim() : "";
		if (!rawBaseUrl || !apiKey || !model) continue;

		let preferredWire = typeof entry.wireApi === "string" ? entry.wireApi.trim().toLowerCase() : "auto";
		if (/\/chat\/completions\/?$/i.test(rawBaseUrl)) preferredWire = "chat_completions";
		else if (/\/responses\/?$/i.test(rawBaseUrl)) preferredWire = "responses";
		if (preferredWire !== "responses" && preferredWire !== "chat_completions") preferredWire = "auto";

		const baseUrl = rawBaseUrl
			.replace(/\/+$/, "")
			.replace(/\/(chat\/completions|responses)$/i, "");
		let parsedUrl;
		try {
			parsedUrl = new URL(baseUrl);
		} catch {
			continue;
		}
		if (parsedUrl.protocol !== "https:" || parsedUrl.username || parsedUrl.password || parsedUrl.search || parsedUrl.hash ||
			parsedUrl.hostname === "localhost" || /\.(?:localhost|local|internal)$/.test(parsedUrl.hostname) ||
			/^\d+(?:\.\d+){3}$/.test(parsedUrl.hostname) || parsedUrl.hostname.startsWith("[")) {
			continue;
		}
		providers.push({
			key: `${i}:${baseUrl}|${model}`,
			host: parsedUrl.host,
			preferredWire,
			responsesEndpoint: `${baseUrl}/responses`,
			chatEndpoint: `${baseUrl}/chat/completions`,
			apiKey,
			model,
		});
	}
	return providers;
}

function isProviderAlive(providerKey, now) {
	const until = providerCooldowns.get(providerKey);
	if (!until) return true;
	if (now >= until) {
		providerCooldowns.delete(providerKey);
		return true;
	}
	return false;
}

function markProviderDead(providerKey, now) {
	providerCooldowns.set(providerKey, now + AI_PROVIDER_COOLDOWN_MS);
}

function hasAliveProvider(providers, now = Date.now()) {
	return providers.some((p) => isProviderAlive(p.key, now));
}

function tailUtf8(str, maxBytes) {
	if (typeof str !== "string" || !str) return "";
	const encoder = new TextEncoder();
	const bytes = encoder.encode(str);
	if (bytes.length <= maxBytes) return str;
	let slice = bytes.subarray(bytes.length - maxBytes);
	let start = 0;
	while (start < slice.length && (slice[start] & 0xc0) === 0x80) start++;
	if (start > 0) slice = slice.subarray(start);
	const decoded = new TextDecoder("utf-8", { fatal: false }).decode(slice);
	const firstNl = decoded.indexOf("\n");
	return firstNl >= 0 && firstNl < 256 ? decoded.slice(firstNl + 1) : decoded;
}

function scrubPii(text) {
	if (typeof text !== "string" || !text) return "";
	let out = text;
	// Windows home path (handles single/double backslash or forward slash)
	out = out.replace(
		/([A-Za-z]:)([\\/]{1,2})Users[\\/]{1,2}[^\\/\s"'`:;,*?<>|]+/gi,
		(_, drive, sep) => `${drive}${sep}Users${sep}Player`
	);
	// macOS / Linux home paths
	out = out.replace(/(\/Users\/)[^/\s"'`:;,*?<>|]+/g, "$1Player");
	out = out.replace(/(\/home\/)[^/\s"'`:;,*?<>|]+/g, "$1player");
	// Minecraft/auth flags and secret fields
	out = out.replace(/(--accessToken(?:=|\s+))(?:"[^"]*"|'[^']*'|\S+)/gi, "$1[REDACTED]");
	out = out.replace(/(--uuid(?:=|\s+))(?:"[^"]*"|'[^']*'|\S+)/gi, "$1[REDACTED]");
	out = out.replace(
		/\b(accessToken|refreshToken|client_secret|apiKey|api_key)\b\s*[:=]\s*(?:"[^"]*"|'[^']*'|\S+)/gi,
		"$1=[REDACTED]"
	);
	// JWT tokens
	out = out.replace(/\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\b/g, "[REDACTED_JWT]");
	// Bearer tokens
	out = out.replace(/\b(Bearer\s+)[A-Za-z0-9._~+/=-]{12,}/gi, "$1[REDACTED]");
	// Email addresses
	out = out.replace(/\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b/g, "[REDACTED_EMAIL]");
	// IPv4 addresses (with optional :port)
	out = out.replace(
		/\b(?:(?:25[0-5]|2[0-4]\d|[01]?\d\d?)\.){3}(?:25[0-5]|2[0-4]\d|[01]?\d\d?)(?::\d{1,5})?\b/g,
		"[REDACTED_IP]"
	);
	return out;
}

function normalizeLocale(localeRaw) {
	const code = clipStr(String(localeRaw || "en").toLowerCase(), 10).split(/[-_]/)[0];
	return SUPPORTED_LOCALES.has(code) ? code : "en";
}

function sanitizeDiagnosisInput(body) {
	const locale = normalizeLocale(body.locale);
	const minecraftVersion = scrubPii(clipStr(body.minecraftVersion, 32));
	const loader = clipStr(String(body.loader || "").toLowerCase(), 24);
	const loaderVersion = scrubPii(clipStr(body.loaderVersion, 48));
	const javaMajor = Number.isFinite(Number(body.javaMajor))
		? Math.trunc(Number(body.javaMajor))
		: null;
	const ramMb = Number.isFinite(Number(body.ramMb))
		? Math.trunc(Number(body.ramMb))
		: null;
	const exitCode = Number.isFinite(Number(body.exitCode))
		? Math.trunc(Number(body.exitCode))
		: null;
	const signalName = scrubPii(clipStr(body.signalName, 48));
	const crashSummary = scrubPii(clipStr(body.crashSummary, 1024));

	const rawLogTail = typeof body.logTail === "string" ? body.logTail : "";
	const scrubbedTail = scrubPii(rawLogTail);
	const logTail = tailUtf8(scrubbedTail, AI_MAX_LOG_BYTES);

	const rawMods = Array.isArray(body.mods) ? body.mods.slice(0, AI_MAX_MODS) : [];
	const mods = [];
	for (const item of rawMods) {
		if (typeof item === "string") {
			const clean = scrubPii(clipStr(item, 140));
			if (clean) mods.push(clean);
		} else if (item && typeof item === "object") {
			const id = scrubPii(clipStr(item.id || item.modId || "", 80));
			const name = scrubPii(clipStr(item.name || item.fileName || "", 96));
			const version = scrubPii(clipStr(item.version || "", 48));
			const enabled = item.enabled !== false;
			if (!id && !name) continue;
			const parts = [id || name];
			if (version) parts.push(`@${version}`);
			if (!enabled) parts.push("(disabled)");
			mods.push(parts.join(" "));
		}
	}

	return {
		locale,
		languageName: SUPPORTED_LOCALES.get(locale) || "English",
		minecraftVersion,
		loader,
		loaderVersion,
		javaMajor,
		ramMb,
		exitCode,
		signalName,
		crashSummary,
		logTail,
		mods,
	};
}

function buildUserPrompt(input) {
	const meta = {
		responseLanguage: `${input.languageName} (${input.locale})`,
		minecraftVersion: input.minecraftVersion || "unknown",
		loader: input.loader || "unknown",
		loaderVersion: input.loaderVersion || "unknown",
		javaMajor: input.javaMajor,
		ramMb: input.ramMb,
		exitCode: input.exitCode,
		signal: input.signalName || null,
		crashSummary: input.crashSummary || null,
		modCount: input.mods.length,
		mods: input.mods,
	};
	return [
		`Write summary, action labels, and action reasons in ${input.languageName} (${input.locale}).`,
		"Environment and mod list (JSON):",
		JSON.stringify(meta),
		"",
		"Crash log tail:",
		input.logTail || "(empty)",
	].join("\n");
}

function extractJsonObject(rawContent) {
	if (typeof rawContent !== "string") return null;
	let trimmed = rawContent.trim();
	if (trimmed.startsWith("```")) {
		trimmed = trimmed.replace(/^```(?:json)?\s*/i, "").replace(/\s*```$/i, "").trim();
	}
	try {
		return JSON.parse(trimmed);
	} catch {
		const start = trimmed.indexOf("{");
		const end = trimmed.lastIndexOf("}");
		if (start >= 0 && end > start) {
			try {
				return JSON.parse(trimmed.slice(start, end + 1));
			} catch {
				return null;
			}
		}
		return null;
	}
}

function normalizeAiAction(raw) {
	if (!raw || typeof raw !== "object") return null;
	const type = clipStr(String(raw.type || "").toLowerCase(), 32);
	if (!ALLOWED_AI_ACTION_TYPES.has(type)) return null;

	const out = { type };
	const label = clipStr(raw.label, 80);
	const reason = clipStr(raw.reason, 220);
	if (label) out.label = label;
	if (reason) out.reason = reason;

	if (type === "install_mod" || type === "update_mod" || type === "disable_mod") {
		const modId = clipStr(raw.modId, 128);
		if (!modId) return null;
		out.modId = modId;
		const versionRange = clipStr(raw.versionRange, 64);
		if (versionRange) out.versionRange = versionRange;
		return out;
	}

	if (type === "update_loader") {
		const loader = clipStr(String(raw.loader || "").toLowerCase(), 24);
		if (loader && !ALLOWED_LOADERS.has(loader)) return null;
		if (loader) out.loader = loader;
		const minVersion = clipStr(raw.minVersion, 48);
		if (minVersion) out.minVersion = minVersion;
		return out;
	}

	if (type === "change_java") {
		const javaMajor = Math.trunc(Number(raw.javaMajor));
		if (!Number.isFinite(javaMajor) || javaMajor < 8 || javaMajor > 25) return null;
		out.javaMajor = javaMajor;
		return out;
	}

	if (type === "change_ram") {
		const ramMb = Math.trunc(Number(raw.ramMb));
		if (!Number.isFinite(ramMb) || ramMb < 512 || ramMb > 65536) return null;
		out.ramMb = ramMb;
		return out;
	}

	return null;
}

function normalizeDiagnosisResponse(parsed) {
	if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) return null;
	const summary = clipStr(parsed.summary, 1500);
	if (!summary) return null;

	const confRaw = clipStr(String(parsed.confidence || "medium").toLowerCase(), 16);
	const confidence =
		confRaw === "high" || confRaw === "medium" || confRaw === "low" ? confRaw : "medium";

	const actions = [];
	if (Array.isArray(parsed.actions)) {
		for (const item of parsed.actions) {
			const clean = normalizeAiAction(item);
			if (clean) {
				actions.push(clean);
				if (actions.length >= 6) break;
			}
		}
	}

	return { summary, confidence, actions };
}

function logProviderFailure(provider, wireApi, status, elapsedMs, reason) {
	console.warn(
		JSON.stringify({
			tag: "ai_provider_error",
			host: provider.host,
			model: provider.model,
			wireApi,
			status,
			elapsedMs,
			reason,
			// Never log arbitrary upstream bodies, even sanitized: a provider can echo credentials or input.
		})
	);
}

function extractTextFromJsonPayload(obj) {
	if (!obj || typeof obj !== "object") return "";
	const chatContent = obj?.choices?.[0]?.message?.content;
	if (typeof chatContent === "string" && chatContent.trim()) return chatContent;
	if (typeof obj.output_text === "string" && obj.output_text.trim()) return obj.output_text;

	const outputs = Array.isArray(obj.output)
		? obj.output
		: (Array.isArray(obj.response?.output) ? obj.response.output : null);
	if (outputs) {
		let collected = "";
		for (const item of outputs) {
			if (!item || typeof item !== "object") continue;
			if (Array.isArray(item.content)) {
				for (const part of item.content) {
					if (part && typeof part.text === "string") collected += part.text;
				}
			}
		}
		if (collected.trim()) return collected;
	}
	return "";
}

function extractAssistantText(rawBody, contentType = "") {
	if (typeof rawBody !== "string" || !rawBody.trim()) {
		return { text: "", streamError: null };
	}
	const trimmed = rawBody.trimStart();
	const isSse =
		contentType.toLowerCase().includes("text/event-stream") ||
		trimmed.startsWith("event:") ||
		trimmed.startsWith("data:") ||
		trimmed.startsWith(":");

	if (!isSse) {
		let parsed;
		try {
			parsed = JSON.parse(rawBody);
		} catch {
			return { text: "", streamError: "invalid_json_response" };
		}
		return { text: extractTextFromJsonPayload(parsed), streamError: null };
	}

	let deltas = "";
	let doneText = "";
	let completedText = "";
	let streamError = null;
	const lines = rawBody.split(/\r?\n/);

	for (const line of lines) {
		if (!line.startsWith("data:")) continue;
		const data = line.slice(5).trim();
		if (!data || data === "[DONE]") continue;
		let ev;
		try {
			ev = JSON.parse(data);
		} catch {
			continue;
		}
		if (!ev || typeof ev !== "object") continue;

		if (ev.type === "response.output_text.delta" && typeof ev.delta === "string") {
			deltas += ev.delta;
		} else if (ev.type === "response.output_text.done" && typeof ev.text === "string") {
			doneText = ev.text;
		} else if ((ev.type === "response.completed" || ev.type === "response.done") && ev.response) {
			const finalText = extractTextFromJsonPayload(ev.response);
			if (finalText) completedText = finalText;
		} else if (ev.type === "error" || ev.type === "response.failed") {
			streamError = ev.error?.message || ev.response?.error?.message || ev.message || ev.type;
		} else {
			const chatDelta = ev?.choices?.[0]?.delta?.content;
			if (typeof chatDelta === "string") deltas += chatDelta;
		}
	}

	return {
		text: completedText || doneText || deltas,
		streamError,
	};
}

function isUnsupportedEndpointResponse(status, bodyText) {
	if (status === 404 || status === 405 || status === 501) return true;
	const lower = (bodyText || "").toLowerCase();
	return lower.includes("unsupported_endpoint") || lower.includes("unsupported endpoint");
}

async function invokeUpstreamAi(provider, userPrompt, wireApi, options = {}, timeoutMs = AI_REQUEST_TIMEOUT_MS) {
	const t0 = Date.now();
	const controller = new AbortController();
	const timer = setTimeout(() => controller.abort(), timeoutMs);
	const isResponses = wireApi === "responses";
	const endpoint = isResponses ? provider.responsesEndpoint : provider.chatEndpoint;

	try {
		let payload;
		if (isResponses) {
			payload = {
				model: provider.model,
				stream: true,
				instructions: AI_SYSTEM_PROMPT,
				input: [{ role: "user", content: userPrompt }],
				store: false,
			};
			if (options.useReasoning !== false) {
				payload.reasoning = { effort: "low" };
			}
		} else {
			payload = {
				model: provider.model,
				temperature: 0.1,
				max_tokens: 700,
				messages: [
					{ role: "system", content: AI_SYSTEM_PROMPT },
					{ role: "user", content: userPrompt },
				],
			};
			if (options.useResponseFormat !== false) {
				payload.response_format = { type: "json_object" };
			}
		}

		const resp = await fetch(endpoint, {
			method: "POST",
			headers: {
				"Content-Type": "application/json",
				Accept: "text/event-stream, application/json",
				Authorization: `Bearer ${provider.apiKey}`,
			},
			body: JSON.stringify(payload),
			redirect: "error",
			signal: controller.signal,
		});

		const responseBody = await readBoundedBytes(resp, 1024 * 1024);
		if (responseBody.tooLarge) {
			logProviderFailure(provider, wireApi, resp.status, Date.now() - t0, "response_too_large");
			return { ok: false, cooldown: true };
		}
		const rawText = new TextDecoder().decode(responseBody.bytes);
		const elapsedMs = Date.now() - t0;

		if (
			!isResponses &&
			options.useResponseFormat !== false &&
			resp.status === 400 &&
			rawText.toLowerCase().includes("response_format")
		) {
			clearTimeout(timer);
			const remainingMs = Math.max(1000, timeoutMs - elapsedMs);
			return invokeUpstreamAi(provider, userPrompt, wireApi, { ...options, useResponseFormat: false }, remainingMs);
		}

		if (
			isResponses &&
			options.useReasoning !== false &&
			resp.status === 400 &&
			rawText.toLowerCase().includes("reasoning")
		) {
			clearTimeout(timer);
			const remainingMs = Math.max(1000, timeoutMs - elapsedMs);
			return invokeUpstreamAi(provider, userPrompt, wireApi, { ...options, useReasoning: false }, remainingMs);
		}

		if (!resp.ok) {
			if (isUnsupportedEndpointResponse(resp.status, rawText)) {
				return { ok: false, unsupportedEndpoint: true, cooldown: false, status: resp.status, elapsedMs, detail: rawText };
			}
			const shouldCooldown =
				resp.status === 401 ||
				resp.status === 403 ||
				resp.status === 429 ||
				resp.status >= 500;
			logProviderFailure(provider, wireApi, resp.status, elapsedMs, "http_error", rawText);
			return { ok: false, cooldown: shouldCooldown };
		}

		const ct = resp.headers.get("Content-Type") || "";
		const { text: assistantText, streamError } = extractAssistantText(rawText, ct);
		if (!assistantText) {
			logProviderFailure(
				provider,
				wireApi,
				resp.status,
				elapsedMs,
				streamError ? "stream_error" : "empty_output",
				streamError || rawText
			);
			return { ok: false, cooldown: Boolean(streamError) };
		}

		const parsed = extractJsonObject(assistantText);
		const normalized = normalizeDiagnosisResponse(parsed);
		if (!normalized) {
			logProviderFailure(provider, wireApi, resp.status, elapsedMs, "invalid_schema", assistantText);
			return { ok: false, cooldown: false };
		}

		return { ok: true, data: normalized };
	} catch (err) {
		const elapsedMs = Date.now() - t0;
		const isTimeout = err && err.name === "AbortError";
		logProviderFailure(
			provider,
			wireApi,
			0,
			elapsedMs,
			isTimeout ? "timeout" : "network_error",
			err ? err.message : "unknown_error"
		);
		return { ok: false, cooldown: true };
	} finally {
		clearTimeout(timer);
	}
}

async function callAiProvider(provider, userPrompt, timeoutMs = AI_REQUEST_TIMEOUT_MS) {
	const cachedWire = providerWireApis.get(provider.key);
	const initialWire =
		provider.preferredWire !== "auto"
			? provider.preferredWire
			: (cachedWire || "responses");

	const firstResult = await invokeUpstreamAi(provider, userPrompt, initialWire, {}, timeoutMs);
	if (firstResult.ok) {
		providerWireApis.set(provider.key, initialWire);
		return firstResult;
	}

	if (firstResult.unsupportedEndpoint && provider.preferredWire === "auto") {
		const fallbackWire = initialWire === "responses" ? "chat_completions" : "responses";
		const secondResult = await invokeUpstreamAi(provider, userPrompt, fallbackWire, {}, timeoutMs);
		if (secondResult.ok) {
			providerWireApis.set(provider.key, fallbackWire);
			return secondResult;
		}
		if (secondResult.unsupportedEndpoint) {
			logProviderFailure(
				provider,
				`${initialWire}->${fallbackWire}`,
				secondResult.status,
				secondResult.elapsedMs,
				"unsupported_endpoint",
				secondResult.detail
			);
			return { ok: false, cooldown: true };
		}
		return secondResult;
	}

	if (firstResult.unsupportedEndpoint) {
		logProviderFailure(provider, initialWire, firstResult.status, firstResult.elapsedMs, "unsupported_endpoint", firstResult.detail);
		return { ok: false, cooldown: true };
	}

	return firstResult;
}

async function handleAiStatus(env) {
	const providers = parseAiProviders(env);
	const available = providers.length > 0 && hasAliveProvider(providers);
	return json(200, { available });
}

async function handleAiDiagnose(request, env, ip) {
	if (request.method !== "POST") return json(405, { error: "method_not_allowed" });
	if (request.headers.get("Origin")) return json(403, { error: "forbidden" });

	const providers = parseAiProviders(env);
	if (!providers.length || !hasAliveProvider(providers)) {
		return json(503, { available: false });
	}

	// Validate payload size and schema before consuming an hourly rate-limit slot.
	let body;
	try {
		body = await readJsonBody(request, AI_MAX_BODY_BYTES);
	} catch (e) {
		const isTooLarge = e && e.message === "body_too_large";
		return json(isTooLarge ? 413 : 400, { error: isTooLarge ? "payload_too_large" : "invalid_request", detail: e.message });
	}

	const sanitized = sanitizeDiagnosisInput(body);
	if (!sanitized.logTail && !sanitized.crashSummary && sanitized.exitCode === null) {
		return json(400, { error: "invalid_request", detail: "missing crash diagnostics input" });
	}

	const limit = await quotaResponse(env, "ai", ip,
		boundedInteger(env.AI_RATE_LIMIT_MAX, AI_DEFAULT_RATE_LIMIT_MAX, 1, 1000),
		boundedInteger(env.AI_GLOBAL_RATE_LIMIT_MAX, 120, 1, 1000),
		boundedInteger(env.AI_RATE_LIMIT_WINDOW_MS, AI_DEFAULT_RATE_LIMIT_WINDOW_MS, 1000, 86400000));
	if (limit) return limit;

	const timeoutMsRaw = parseInt(env.AI_TIMEOUT_MS || String(AI_REQUEST_TIMEOUT_MS), 10);
	const timeoutMs = Number.isFinite(timeoutMsRaw)
		? Math.max(5000, Math.min(30000, timeoutMsRaw))
		: AI_REQUEST_TIMEOUT_MS;

	const userPrompt = buildUserPrompt(sanitized);
	for (const provider of providers) {
		const now = Date.now();
		if (!isProviderAlive(provider.key, now)) continue;

		const result = await callAiProvider(provider, userPrompt, timeoutMs);
		if (result.ok) {
			return json(200, result.data);
		}
		if (result.cooldown) {
			markProviderDead(provider.key, Date.now());
		}
	}

	console.warn(JSON.stringify({ tag: "ai_all_providers_failed", count: providers.length }));
	return json(503, { available: false });
}

// ---------------------------------------------------------------------------

export default {
	async fetch(request, env, ctx) {
		const ip = request.headers.get("CF-Connecting-IP") || "unknown";

		const url = new URL(request.url);
		const path = url.pathname.replace(/\/+$/, "");

		if (path === "/health") return json(200, { status: "ok" });

		if (path === "/ai/status") {
			if (request.method !== "GET") return json(405, { error: "method_not_allowed" });
			return handleAiStatus(env);
		}

		if (path === "/ai/diagnose") {
			return handleAiDiagnose(request, env, ip);
		}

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
