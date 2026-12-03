# Source

- `DMT.Setup/` — WPF installer and elevated local service/acquisition manager (`net10.0-windows`). First physical-PC pilot blocked.
- `DMT.Inventory/` — SQLite imports, current/history queries, exports and verified share archiving.
- `DMT.Web/` — dashboard/API, explicit acquisition CLI, installed-mode authentication and owned Caddy process (`net10.0`).

See [recovery](../docs/RECOVERY.md), [status](../docs/STATUS.md) and [development usage](../docs/INVENTORY-DEVELOPMENT.md). No MT checkout or company reports are needed to build/test DMT.

- `DMT.Acquisition/` — independent Windows service for queued/manual and daily acquisition with no interactive login.

The server preview and installed upgrade need real SCM/ACL/SMB acceptance; see [server operations](../docs/SERVER-OPERATIONS.it.md).
