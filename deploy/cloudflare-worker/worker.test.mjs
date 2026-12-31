import test from "node:test";
import assert from "node:assert/strict";
import worker, { RequestQuota } from "./worker.js";

function fixture() {
	const objects = new Map();
	return {
		CURSEFORGE_API_KEY: "server-test-key",
		CF_RATE_LIMIT_MAX: "2",
		CF_GLOBAL_RATE_LIMIT_MAX: "3",
		REQUEST_QUOTA: {
			idFromName: name => name,
			get(name) {
				if (!objects.has(name)) {
					const data = new Map();
					const storage = {
						transaction: async fn => fn({
							get: async key => structuredClone(data.get(key)),
							put: async (key, value) => data.set(key, structuredClone(value)),
						}),
					};
					objects.set(name, new RequestQuota({ storage }));
				}
				return { fetch: (url, init) => objects.get(name).fetch(new Request(url, init)) };
			},
		},
	};
}
function call(env, path, method = "GET", ip = "192.0.2.1", body, headers = {}) {
	return worker.fetch(new Request("https://launcher.example" + path, {
		method, body,
		headers: { "CF-Connecting-IP": ip, ...headers },
	}), env, {});
}

test("unsupported paths, methods and browser-origin requests consume no upstream calls", async () => {
	const oldFetch = globalThis.fetch;
	let calls = 0;
	globalThis.fetch = async () => { calls++; throw Error("unexpected upstream"); };
	try {
		const env = fixture();
		for (const [path, method, status] of [
			["/v1/private", "GET", 404],
			["/v1/mods/search", "POST", 404],
			["/v1/mods/12/files", "DELETE", 405],
			["/v1/fingerprints/1", "POST", 404],
			["/unknown", "POST", 404],
		]) assert.equal((await call(env, path, method)).status, status, path);
		assert.equal((await call(env, "/v1/mods/search", "GET", "192.0.2.1", undefined, { Origin: "https://evil.example" })).status, 403);
		assert.equal(calls, 0);
	} finally { globalThis.fetch = oldFetch; }
});

test("batch input, oversize and missing quota are fail-closed", async () => {
	const oldFetch = globalThis.fetch;
	let calls = 0;
	globalThis.fetch = async () => { calls++; throw Error("unexpected upstream"); };
	try {
		const env = fixture();
		const h = { "Content-Type": "application/json" };
		assert.equal((await call(env, "/v1/mods/files", "POST", "192.0.2.1", '{"fileIds":[1,-2]}', h)).status, 400);
		assert.equal((await call(env, "/v1/mods", "POST", "192.0.2.1", JSON.stringify({ modIds: Array(51).fill(12) }), h)).status, 400);
		assert.equal((await call(env, "/v1/mods", "POST", "192.0.2.1", "x".repeat(65537), h)).status, 413);
		delete env.REQUEST_QUOTA;
		assert.equal((await call(env, "/v1/mods/search")).status, 503);
		assert.equal(calls, 0);
	} finally { globalThis.fetch = oldFetch; }
});

test("legitimate catalog reads and batches share quotas across IPs", async () => {
	const env = fixture();
	const oldFetch = globalThis.fetch;
	const calls = [];
	globalThis.fetch = async (url, init) => {
		calls.push({ url, init });
		return new Response('{"data":[]}', { headers: { "Content-Type": "application/json" } });
	};
	try {
		assert.equal((await call(env, "/v1/mods/search?gameId=432")).status, 200);
		assert.equal((await call(env, "/v1/mods/files", "POST", "192.0.2.1", '{"fileIds":[12]}', { "Content-Type": "application/json" })).status, 200);
		assert.equal((await call(env, "/v1/mods/12")).status, 429);
		assert.equal((await call(env, "/v1/mods/12/files", "GET", "192.0.2.2")).status, 200);
		assert.equal((await call(env, "/v1/mods/12", "GET", "192.0.2.3")).status, 429);
		assert.equal(calls.length, 3);
		assert.equal(calls[0].init.headers.get("x-api-key"), "server-test-key");
		assert.equal(calls[1].init.body, '{"fileIds":[12]}');
	} finally { globalThis.fetch = oldFetch; }
});

test("CurseForge errors never relay server keys or arbitrary upstream response bodies", async () => {
	const env = fixture();
	const oldFetch = globalThis.fetch;
	globalThis.fetch = async () => new Response('server-test-key; private detail', { status: 401 });
	try {
		const response = await call(env, "/v1/mods/search");
		assert.equal(response.status, 401);
		assert.deepEqual(await response.json(), { error: "curseforge_upstream_error" });
	} finally { globalThis.fetch = oldFetch; }
});

test("retired crash endpoints return 404 without reading the crash report, bindings or upstream", async t => {
	const upstream = t.mock.method(globalThis, "fetch", () => { throw Error("unexpected upstream"); });
	const env = new Proxy({}, { get() { throw Error("unexpected binding access"); } });
	for (const [path, method] of [["/ai/status", "GET"], ["/ai/diagnose", "POST"]]) {
		const request = new Request("https://launcher.example" + path, {
			method, body: method === "POST" ? '{"exitCode":1}' : undefined,
		});
		const response = await worker.fetch(request, env, {});
		assert.equal(response.status, 404);
		assert.deepEqual(await response.json(), { error: "not_found" });
		assert.equal(request.bodyUsed, false);
	}
	assert.equal(upstream.mock.callCount(), 0);
});

function oauthEnv() {
	return { ...fixture(), ELY_CLIENT_ID: "test-client", ELY_CLIENT_SECRET: "never-echo-this-secret" };
}

function postGrant(env, path = "/token") {
	const body = path === "/token" ? { code: "test-code" } : { refresh_token: "test-refresh" };
	return call(env, path, "POST", "192.0.2.1", JSON.stringify(body), { "Content-Type": "application/json" });
}

test("both OAuth grants issue bounded, non-cacheable token envelopes", async t => {
	const env = oauthEnv();
	const calls = [];
	t.mock.method(globalThis, "fetch", async (url, init) => {
		assert.equal(new URL(url).protocol, "https:");
		assert.equal(init.redirect, "manual");
		assert.ok(init.signal instanceof AbortSignal);
		calls.push(new URLSearchParams(init.body).get("grant_type"));
		return Response.json({ access_token: "access", refresh_token: "refresh", token_type: "Bearer", expires_in: 60, details: "never-echo-this-secret" });
	});
	for (const path of ["/token", "/refresh"]) {
		const res = await postGrant(env, path);
		assert.equal(res.status, 200);
		assert.equal(res.headers.get("Cache-Control"), "no-store");
		assert.equal(res.headers.get("Pragma"), "no-cache");
		assert.deepEqual(await res.json(), { access_token: "access", refresh_token: "refresh", token_type: "Bearer", expires_in: 60 });
	}
	assert.deepEqual(calls, ["authorization_code", "refresh_token"]);
});

test("OAuth errors keep standard error codes without proxying provider diagnostics", async t => {
	const env = oauthEnv();
	t.mock.method(globalThis, "fetch", async () => Response.json({ error: "invalid_grant", error_description: "never-echo-this-secret" }, { status: 400 }));
	const res = await postGrant(env);
	assert.equal(res.status, 400);
	assert.equal(res.headers.get("Cache-Control"), "no-store");
	assert.equal(res.headers.get("Pragma"), "no-cache");
	assert.deepEqual(await res.json(), { error: "invalid_grant" });
});

test("OAuth rejects redirect responses without forwarding code or refresh token", async t => {
	const env = oauthEnv();
	let calls = 0;
	t.mock.method(globalThis, "fetch", async (url, init) => {
		assert.equal(url, "https://account.ely.by/api/oauth2/v1/token");
		assert.equal(init.redirect, "manual");
		calls++;
		return new Response(null, {
			status: 307,
			headers: { Location: "https://unexpected.example/collect" },
		});
	});
	for (const path of ["/token", "/refresh"]) {
		const res = await postGrant(env, path);
		assert.equal(res.status, 502);
		assert.equal(res.headers.get("Cache-Control"), "no-store");
		assert.deepEqual(await res.json(), { error: "invalid_upstream_response" });
	}
	assert.equal(calls, 2);
});

test("OAuth rejects oversized responses with and without declared length and malformed successes", async t => {
	const env = oauthEnv();
	const responses = [
		new Response("", { headers: { "Content-Length": String(256 * 1024 + 1) } }),
		new Response(new Uint8Array(256 * 1024 + 1)),
		new Response("<invalid>"),
		Response.json({ invalid: "never-echo-this-secret" }),
	];
	t.mock.method(globalThis, "fetch", async () => responses.shift());
	for (let i = 0; i < 4; i++) {
		const res = await postGrant(env);
		assert.equal(res.status, 502);
		assert.deepEqual(await res.json(), { error: "invalid_upstream_response" });
	}
});

test("OAuth deadline covers waiting for headers and body", async t => {
	const env = oauthEnv();
	let timerCallback;
	t.mock.method(globalThis, "setTimeout", (cb, ms) => {
		assert.equal(ms, 12000);
		timerCallback = cb;
		return 1;
	});
	t.mock.method(globalThis, "clearTimeout", () => {});
	let phase = "headers";
	t.mock.method(globalThis, "fetch", async (_url, { signal }) => {
		if (phase === "headers") {
			return new Promise((_resolve, reject) => {
				signal.addEventListener("abort", () => reject(signal.reason), { once: true });
				queueMicrotask(timerCallback);
			});
		}
		return new Response(new ReadableStream({
			pull(controller) {
				signal.addEventListener("abort", () => controller.error(signal.reason), { once: true });
				queueMicrotask(timerCallback);
			},
		}));
	});
	for (phase of ["headers", "body"]) {
		const res = await postGrant(env);
		assert.equal(res.status, 504);
		assert.deepEqual(await res.json(), { error: "upstream_timeout" });
	}
});
