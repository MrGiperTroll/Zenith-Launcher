---
name: plugin-dev-and-lifecycle
description: Develop, debug, and test Zenith Launcher Plugin API v3 JS (Jint) and C# plugins, bundled plugins, scoped permissions, UI slots, and runtime constraint safety.
---

# Plugin Dev & Lifecycle (Plugin API v3)

## When to Use
- Modifying `Services/Plugins/**` (host bridge, Jint runtime, scoped host, service registry, UI slots).
- Modifying `BundledPlugins/*.js` (e.g., `crash-doctor.js`).
- Adding or debugging plugin lifecycle, permission, IPC/exchange, or regression tests in `tests/ZenithLauncher.Tests/Plugins/**`.

## Runtime & Safety Invariants
1. **Jint execution scopes**
   - Read Services/Plugins/Js/JsPluginInstance.cs. Under EngineLock, use ExecuteWhileHoldingLock for runtime callbacks and promise processing. Reset constraints only at outermost execution depth. Nested JS to host to JS calls share the outer budget.
   - Inspect JsPluginRuntime.cs for startup limits. Test nested calls, cancellation, failed initialization and repeated unload. Preserve passive inspection, approval and rollback ordering in PROJECT.md.
   - Separate host work `try/catch` from `ProcessTasks()` `try/catch` so a JS continuation error reports to `ReportRuntimeError` without double-settling the promise.
2. **Bounded I/O & Memory in JS Plugins**
   - For potentially huge files (`latest.log`, crash reports), pass `maxChars` to `api.fs.readText(path, maxChars)` so the host reads bounded head+tail bytes without allocating the entire file.
   - Cap in-memory log buffers and individual stored line lengths in `onGameLog`, and trim in batches (`slice(-N)`) rather than shifting on every line (`splice(0, 1)`).
3. **Scoped Security & Clean Unload**
   - All FS, HTTP, account, and instance calls MUST route through `PluginScopedHost` permission checks.
   - On `Dispose()` / unload: cancel timers, unregister UI slots/callbacks, clear handlers, and never deadlock on `_engineLock` during rollback.
   - Preserve binary compatibility of public `IPluginHost` interfaces for external C# plugins.

## Verification Steps
1. Add or update targeted tests in `tests/ZenithLauncher.Tests/Plugins/` (stress-test high-volume callbacks, async promise continuations, permission boundaries, and clean unload).
2. Pass `TestContext.Current.CancellationToken` to async test calls (`xUnit1051`).
Run the checks in AGENTS.md. Report the failure case, regression coverage and actual results.
