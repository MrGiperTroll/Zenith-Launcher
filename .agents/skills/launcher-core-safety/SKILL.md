---
name: launcher-core-safety
description: Enforce async/concurrency safety, atomic file persistence, multi-source catalog fault isolation, and process/download resilience in Zenith Launcher core services.
---

# Launcher Core Safety

## When to Use
- Editing core services under `Services/**` (launch pipeline, instances, Java discovery, accounts, downloads, Modrinth/CurseForge catalog, settings).
- Debugging hangs, infinite loading skeletons, race conditions, corrupted JSON configs, or unhandled background exceptions.

## Mandatory Invariants
1. **Strict Async / Zero Deadlocks**
   - Never use `.Result`, `.Wait()`, or `.GetAwaiter().GetResult()`.
   - Never swallow exceptions with empty `catch {}`; log with context or surface a localized user-facing error.
2. **Guaranteed Loading-State Cleanup**
   - Every async load/refresh operation MUST reset `IsLoading` / `IsBusy` inside a `finally` block (guarding against stale request overwrite via a request ID or active `CancellationTokenSource` check).
   - Handle `OperationCanceledException` explicitly as benign cancellation, never leaving skeletons stuck.
3. **Multi-Source Fault Isolation**
   - When querying multiple providers in parallel (e.g., Modrinth + CurseForge), catch per-provider failures and timeouts individually so one degraded API still lets the healthy provider render results.
4. **Atomic Persistence & Bounded Streams**
   - Use `AtomicFileWriter` for config, instance metadata, and manifest writes so crashes never leave half-written JSON.
   - Bound stream/log reads on untrusted or huge files (e.g., `latest.log`, mod archives) and validate zip/archive extraction paths against directory traversal.
5. **Operation context and selection**
   - Pass explicit target identifiers, version, loader, provider and options through the service contract; do not silently substitute current/global/default values after an await. Resolve compatibility once against the intended target and validate the resulting artifact.
   - Distinguish a provisional search match from a concrete installable version. Test selection retention at the actual operation boundary, including switching context or receiving a stale response.
6. **Process & Lifecycle Hygiene**
   - Dispose `CancellationTokenSource`, `HttpResponseMessage`, and `Process` handles cleanly.
   - Keep game launch session IDs isolated so interleaved launches never mix logs or exit handlers.

## Verification Steps
1. Write or extend unit tests covering the failure mode (timeout, cancellation race, single-provider failure, or corrupted/oversized input).
Run the checks in AGENTS.md. Report the failure case, regression coverage and actual results.
