# Changelog

## 0.1.7

- The worker reads saved preferences and restart history in one pass. It checks every field and rejects invalid values before applying any state. The saved format is unchanged.
- Healthy checks skip the Windows session lookup used for process inspection. The first repair candidate still gets a full process check.
- During a restart countdown the supervisor reuses the checks it just performed for that channel. Explicit rescans, checks on other channels and the final check before stopping Discord still run.

## 0.1.6

- The service groups short bursts of installer writes for 500 ms. Continuous writes cannot delay the first scan indefinitely, and changes during a scan still trigger a follow-up.
- Healthy workers skip process enumeration and reuse the exact matching cache entry after checking its hash, loader contents and local Vencord assets. Creating a cache entry and removing a completed repair journal still require fresh inspections.
- A confirmed size or hash mismatch in the matching cache file stops that scan immediately and preserves the file and repair journal. Temporary file locks still allow retries.
- A Discord main process that starts during the first scan of an unpatched version defers automatic restart. Starting a new renderer or other child process leaves eligibility unchanged.
- Status rechecks incomplete scans when a Discord version directory appears.

## 0.1.5

Reduces unnecessary notification and worker work while preserving restart consent and conservative repair guards.

- Parent-folder watchers subscribe only to name changes. Ordinary log appends no longer wake workers; name changes and deletions still notify. Log filtering does not perform privileged filesystem lookups.
- User-folder inspection and subscriptions run under the ordinary user token, with asynchronous identity flow suppressed. Deferred process-wait enrollment uses the same ordinary filesystem scope.
- Process inspection excludes sessions confirmed to belong to another account before opening executable handles. Same-account sessions and unknown session ownership still receive the conservative process checks.
- An already-deferred running session returns immediately instead of polling through file settling. Full-exit repair and retry cooldowns remain unchanged.
- Metadata scans refuse oversized flat directories before adding more than the supported number of records.
- Documentation states exactly when background-staged updates remain deferred and how to handle a stopped service that reports a failed exit.
- Native Windows test scripts load test assemblies by path, and the ordinary-user acceptance runner rejects skipped GUI coverage.

## 0.1.4

Fixes countdown cancellation caused by child-process churn and log writes when an update is first observed in an eligible young session. Verified on a real Discord Stable install with a simulated host update; background-staged updates first seen in an established session can remain deferred.

- The restart countdown identifies a Discord session by its main process only. Discord's child processes (GPU, renderer, utility, crash handler) start and exit throughout a session; previously the first such change after an update restart deferred the generation, so the countdown rarely appeared. Stopping a session still ends every Discord process under the root that existed when termination began, and never chases a session started afterwards.
- Discord's own log files (for example the module updater's dispatch.log, written about 30 seconds after start) no longer count as installation changes. Previously they reset settling and cancelled a countdown already on screen.
- The helper log records why a countdown ended with fixed categories: accepted, declined, or invalidated with the failed check (for example FilesChanged or ProcessesChanged).
- The setup UI test no longer loads an executable from bytes or decodes an encoded command, which antivirus products quarantine.

## 0.1.3

Healthy idle no longer wakes the worker for unrelated activity. The service watches the folders above each Discord and Vencord root so it can see a root appear or disappear, but it also treated every timestamp change on those folders as relevant. Other apps adding or removing files directly in LocalAppData, AppData or the profile therefore launched a worker (at most one per ten seconds). Ancestor folders now count only when they are created, deleted or renamed. Found on a real installation, where an unrelated burst caused eleven idle worker runs in two minutes.

## 0.1.2

Setup and the service now name the exact file or folder when they refuse an ownership or permission check, with the action to take. A real installation was refused because extra user grants on the all-users Start Menu folder made the shortcut location user-deletable, and the old message did not say where.

## 0.1.1

Reliability and performance release.

- Installation metadata scans enumerate each directory once instead of querying every entry's ancestors. On a real Discord Stable install one scan dropped from about 1.9 seconds to about 21 milliseconds, keeping the restart countdown and Status responsive during repair.
- Archive renames hash and rename one held file handle, so the renamed bytes are exactly the validated bytes.
- A repair interrupted after its final rename removes its own transaction journal, reading and deleting the same held file.
- One unsupported channel root (for example a junction) or one failed directory subscription is refused alone instead of blocking the other channels, in both the worker and the service. A corrected root is picked up without restarting Status.
- State never saves a file larger than it can read back, persisted process cohorts are fixed-size digests, and a full generation history retires only versions that no longer exist and no longer limit restarts.
- A failed stop, repair, relaunch or post-restart check after a visible countdown opens Status, and the reason stays listed after later scans.
- Setup publishes its commit marker by rename, creates the service demand-start until fully configured, and recovers a service whose creation or first start was interrupted.

## 0.1.0

Initial Windows release: event-driven LocalSystem broker, bounded ordinary-user repair workers, on-demand Status / Setup, protected UAC machine installation with verified interruption recovery, and two-executable source/checksum packaging. Recognized local-loader caching, no-overwrite archive transactions, visible cancelable restart consent and durable repair limits remain in the ordinary worker. No resident tray, per-user logon task, telemetry or automatic downloads. Releases are unsigned.
