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

test("AI refuses insecure or credential-bearing configured provider URLs", async () => {
	const env = fixture();
	env.AI_ENABLED = "true";
	for (const baseUrl of ["http://api.example/v1", "https://user:pw@api.example/v1", "https://api.example/v1?secret=x", "https://localhost/v1"]) {
		env.AI_PROVIDERS_JSON = JSON.stringify([{ baseUrl, apiKey: "fixture", model: "fixture" }]);
		assert.deepEqual(await (await call(env, "/ai/status")).json(), { available: false });
	}
	env.AI_PROVIDERS_JSON = JSON.stringify([{ baseUrl: "https://api.example/v1", apiKey: "fixture", model: "fixture" }]);
	assert.deepEqual(await (await call(env, "/ai/status")).json(), { available: true });
});

test("upstream AI is never reached without quota binding", async () => {
	const env = fixture();
	env.AI_ENABLED = "true";
	env.AI_PROVIDERS_JSON = JSON.stringify([{ baseUrl: "https://api.example/v1", apiKey: "fixture", model: "fixture" }]);
	delete env.REQUEST_QUOTA;
	const result = await call(env, "/ai/diagnose", "POST", "192.0.2.1", '{"exitCode":1}', { "Content-Type": "application/json" });
	assert.equal(result.status, 503);
	assert.deepEqual(await result.json(), { error: "quota_unavailable" });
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

test("AI requests do not follow redirects or log upstream response bodies", async () => {
	const env = fixture();
	env.AI_ENABLED = "true";
	env.AI_PROVIDERS_JSON = JSON.stringify([{ baseUrl: "https://provider.example/v1", apiKey: "ai-secret-fixture", model: "fixture" }]);
	const oldFetch = globalThis.fetch;
	const oldWarn = console.warn;
	const logs = [];
	try {
		console.warn = message => logs.push(message);
		globalThis.fetch = async (url, init) => {
			assert.ok(url.startsWith("https://provider.example/"));
			assert.equal(init.redirect, "error");
			assert.equal(init.headers.Authorization, "Bearer ai-secret-fixture");
			return new Response("ai-secret-fixture raw provider payload", { status: 401 });
		};
		const result = await call(env, "/ai/diagnose", "POST", "192.0.2.1", '{"exitCode":1}', { "Content-Type": "application/json" });
		assert.equal(result.status, 503);
		assert.ok(logs.length > 0);
		assert.doesNotMatch(logs.join("\n"), /ai-secret-fixture|raw provider payload/);
	} finally {
		globalThis.fetch = oldFetch;
		console.warn = oldWarn;
	}
});
