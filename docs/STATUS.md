# DMT development status — 2026-11-27

This document is a recovery handoff, not a production-readiness claim. The repository contains the implementation and synthetic verification; private inventories and machine configuration are excluded.

## Server-operations preview 0.3

The operator confirmed the physical 0.2 installer, dashboard/login and explicit acquisition/archive completed successfully. The earlier missing final result was an operation still verifying its archive. The original pilot-stall item below is historical; no claim is made that every Windows failure mode was reproduced.

Current source adds an always-on localhost Control/Admin service, an independent acquisition Windows service with durable queue/daily scheduling/catch-up/retry, app/web settings and request/status tracking, shared password changes, GitHub release offers and an owned-installation upgrade with private backup. The favicon is included on dashboard/login pages. BIOS/GPU controls now prepare a fixed read-only PowerShell/WinRM preflight; an endpoint DMT agent is not required (ADR 0006 supersedes that direction in ADR 0005).

See [server setup, identities, limits and upgrade procedure](SERVER-OPERATIONS.it.md). LocalSystem control is privileged and remains loopback-only with authentication/CSRF and fixed owned-service commands. Acquisition defaults to NetworkService; real SMB permissions and any administrator-configured service identity must be verified. No service, account or share-permission changes have been performed in the development VM.

Outstanding acceptance: actual SCM/UAC/ACL upgrade/rollback, retained HTTPS trust/password/history on the physical host, source access under the service identity, manual and unattended scheduled acquisition, and admin access while inventory is stopped. Signing, LAN/multi-user hardening, complete uninstall and schema-changing upgrades are still pending. Release checks offer official downloads; silent automatic installation is not implemented.

## Local installer preferences — 2026-11-27

Candidate `0.2.0-local.3` uses an 8-character minimum for the currently local-only administrator, consistently in setup, password reset and shared credential creation. Hashing, authentication and rate limiting are retained. New installations store their operational database at `%ProgramData%\DMT\DB\DMT-data.sqlite`; the migration picker is explicitly a source, not an operational location. The final path is shown read-only and recorded in installation/runtime configuration. The manager preserves compatibility with the previous `data/dmt.sqlite` location; existing installations are not moved. Two additional password-boundary tests bring the setup/runtime harness to 23 assertions. Physical installation acceptance remains pending.

## Retry candidate — 2026-11-26

`0.2.0-local.2` removes the synchronous wait on asynchronous named-pipe progress in the WPF worker: deployment callbacks are awaited end-to-end, and the transport does not capture a dispatcher. A deterministic regression test uses a non-pumping STA context with delayed writes and checks completion, protocol fields and cancellation (21 setup/runtime assertions total). This confirms a code-level deadlock risk was removed; it does not establish that this was the only cause of the physical-PC stall.

Logs now start before pipe connection under `%LOCALAPPDATA%\DMT\SetupLogs`, are flushed to disk at every phase and record directory/ACL and migration boundaries without serializing the installation plan or password. Progress writes are bounded to 30 seconds and `sc.exe` waits to 45 seconds; payload copying reports every 25 files. There is not yet a universal timeout/recovery mechanism for synchronous filesystem/SQLite calls. The footer uses the executable's actual informational version.

Before retrying on a previously interrupted PC, run `Get-DmtInstallationDiagnostics.ps1` from the extracted package. It inspects service/process/directory state and candidate version/hash without reading database/configuration secrets, changing permissions, stopping services or deleting anything. Review partial state before choosing recovery; the candidate still refuses an existing installation. Do not remove the previous installation automatically.

The software dashboard now distinguishes matching software-entry count from distinct asset count, across all result pages. A broad product search includes subcomponents and multiple reported versions; it is not an installed-computer count.

## Available implementation

- .NET 10 WPF setup, existing branding/port inspection and external language packs, including the hidden Klingon pack.
- SQLite incremental imports, transactional UUID/serial identity, snapshotId deduplication/conflict detection, original-byte BLOBs and SHA-256, collection/import timestamps and per-file outcomes.
- ASP.NET Core loopback dashboard: current computer/OS/software searches, product grouping, computer details/history, maintenance review, filtered full CSV and hostname TXT/CSV exports. Current results use only each asset's newest observation; old observations remain in history.
- Explicit acquisition and verified archiving to `archiviati`, optional conflict quarantine/pruning with newer verified evidence, monthly ZIPs with manifests and closed-month catch-up. Standalone import remains read-only. Original report content is never rewritten.
- Local WPF service manager with start/restart/stop, dashboard link, acquisition/archive and administrator-password reset.
- Fresh-install code: self-contained runtimes, hashed payload, optional SQLite Backup migration, automatic LocalService Windows service, owned Caddy process, dedicated localhost HTTPS CA and instance health check. Installed mode has local-admin cookie authentication, PBKDF2, CSRF, login rate limiting and password-reset session revocation. Development mode remains unauthenticated and loopback-only.
- Separately invoked, opt-in PDF24/Cisco VPN GPO helpers with synthetic tests. These are not a DMT remote execution channel.

## Blocking installer incident — open ([issue #2](https://github.com/Kraugh/DMT/issues/2))

The first physical-PC pilot of `0.2.0-local.1` stalled for approximately one hour on **"Creazione delle directory programmi e dati DMT"**, around 35%, and the user stopped it. The cause has not been diagnosed. The screenshot footer still displayed `0.1.0-dev`, so version presentation/actual package identification also need review. No successful physical-PC installation has been demonstrated.

Next investigation:

1. Identify the exact executable version/hash and retain the interrupted state before any retry or cleanup.
2. Inspect both setup processes and private `%TEMP%\DMT-Setup-*.log` files if present. Current logging writes a file on caught exceptions only, so a hung operation may leave **no log**.
3. Inspect existing `%ProgramFiles%\DMT`, `%ProgramData%\DMT` and the `DMT` service without overwriting or deleting resources. Record ACLs and ownership privately.
4. Reproduce with synthetic data. Check named-pipe progress, WPF synchronization context, synchronous progress callbacks, ACL/directory creation and child-process termination; these are hypotheses, not established causes.
5. Add phase-level durable diagnostics, explicit elapsed-time/status reporting, bounded or cancellable operations and a safe interrupted-install recovery procedure.
6. Only then repeat UAC, SCM, LocalService ACL, trusted HTTPS, automatic-start, restart/stop, migration and acquisition acceptance on the physical pilot.

The installer currently refuses an existing installation; there is no complete upgrade/uninstaller. Do not recommend forcing a reinstall over partial state. Checkpoint installer packages are diagnostic previews, not a stable release.

## Unfinished work to retain

| Work | State / next acceptance |
| --- | --- |
| Acquisition scheduling | Manual acquisition works. Configurable periodic import is not implemented; archive catch-up is separate and does not import. Services must use explicit UNC/identity design, not assume an interactive mapped drive. |
| Archive performance / visibility | Planning rescans staged evidence and can take minutes on a share. Add phase progress/cancellation and safe incremental evidence caching without reducing verification. |
| Changes during collection | A report may change between import and archive verification. Conflict retention works; improve diagnosis and stable-write detection without altering MT or replacing accepted bytes. |
| Source ZIP intake | Automatic import scans loose root JSON only. Arbitrary source ZIPs are not automatically imported; design explicit, bounded, safe recovery/import and conflict reporting. |
| Historical fleet comparisons | All snapshots exist, but no end-to-end as-of-date fleet query/comparison UI yet. Add latest-observation-at-or-before-date semantics and freshness rules; do not infer retirement from silence. Index software installation/filesystem dates only with their distinct meanings. |
| BIOS/GPU actions | Candidate review exists from acquired reports. Fresh manufacturer applicability checks, enrolled agent, authenticated job transport, package verification and update execution are absent. No remote updates/reboots are performed. See ADR 0005. |
| Encryption | Raw evidence retained. Dedicated UI distinguishing unknown/available/partial encryption state and full BitLocker evidence is pending. `encrypted` alone is insufficient. |
| Authentication / LAN | Installed local-admin flow exists. Read-only/multi-user roles, tenant administration, LAN access and enterprise certificates remain pending. Tenant-scoped data is not a complete authorization system. |
| Localization | Nine key-complete packs. New operational strings are complete in Italian/English; other packs contain English drafts. Review translations, error text, version display and accessibility. |
| Data durability | Manual SQLite Backup migration exists. Automated consistent backup/restore, retention, rebuild from originals/ZIP manifests and verified disaster recovery are not complete. GitHub is a code backup, not an inventory backup. |
| GPO deployment helpers | Synthetic tests exist. Production deployment/results must be verified independently; no claim that every endpoint was updated or removed. |
| Distribution | Windows x64 self-contained build exists. Code signing, supported upgrade/uninstall, successful physical pilot and stable release remain open. |

## Verification boundary

Run the commands in [RECOVERY.md](RECOVERY.md) and [tests/README.md](../tests/README.md). The Windows workflow repeats build, inventory tests, language parity, report-text tests, mocked GPO tests, payload verification and synthetic HTTPS/authentication/process-ownership integration. It never registers a service, changes machine certificate trust, contacts company endpoints or imports company reports.

The known local test counts are 133 inventory assertions, 21 setup/runtime assertions, 19 report-text assertions, 25 PDF24 assertions and 16 Cisco assertions, plus nine-pack language parity. Passing these checks does not close the installer incident above. Open work is also tracked in [ROADMAP.md](../ROADMAP.md), [ingestion issue #1](https://github.com/Kraugh/DMT/issues/1) and [installer blocker #2](https://github.com/Kraugh/DMT/issues/2).

## Garanzie Dell — 2026-12-03

Vista e registrazione coperture implementate nel candidato locale: nessuna scadenza reale ancora acquisita, nessun accesso TechDirect/API disponibile. Guida: [WARRANTIES.it.md](WARRANTIES.it.md). Schema SQLite 2; 178 verifiche inventario/garanzie e 53 integrazione HTTPS superate con dati sintetici. Distribuzione installer e integrazione della fonte reale ancora da completare.

## Aggiornamento 0.3.0-preview.2 — 2026-12-03

Il pilota fisico 0.2 → preview.1 ha rilevato `caddy.exe` ancora in uso durante la sostituzione: il vecchio arresto poteva essere trattato come guasto e attivare il riavvio SCM durante il backup. Preview.1 e' superata per gli aggiornamenti.

Preview.2 registra lo stop volontario prima di terminare Caddy; durante l'upgrade salva i tipi di avvio dei soli servizi gestiti, li tiene Disabled fino alla fine della sostituzione e attende il rilascio dei file prima delle modifiche. Ripristina i tipi di avvio originali e conserva una copia privata `service-start-modes.json` nel backup di upgrade. Non altera le azioni di recupero del servizio principale.

Build senza errori/avvisi e 70 verifiche locali di integrazione: tre arresti reali di Caddy senza errore critico, rilevamento del file eseguibile occupato e rilascio dopo lo stop, HTTPS e autenticazione. La registrazione SCM e l'aggiornamento dell'installazione fisica restano da riprovare con il nuovo candidato. Nessun aggiornamento o ripristino del database aziendale e' stato eseguito dalla VM.

Il candidato [0.3.0-preview.2](https://github.com/Kraugh/DMT/releases/tag/0.3.0-preview.2) e' pubblicato con ZIP e SHA-256. La verifica Windows CI completa e' passata: [run 47159865303](https://github.com/Kraugh/DMT/actions/runs/47159865303). Rimane aperto il nuovo tentativo sul pilota fisico.
