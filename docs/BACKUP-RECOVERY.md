# Backup and recovery

> **Status:** the in-app **Automatic Daily Backup** (Settings → Backup, plan [01](plans/01-backup-feature-plan.md)) is built.
> It replaces the scheduled task below: **do not register `register-backup-task.ps1`** on new installations. The PowerShell
> scripts remain as the **emergency tool** for when the API itself cannot start.

## In-app backup (normal use)

- **Where:** Settings → Backup, administrators with `admin.backup`. Changes, Backup Now and Restore work only on the Main Computer;
  other PCs see the status and the log.
- **When:** daily at the chosen time (default 20:00, Main Computer local time) while the API service runs. A missed backup
  runs when the service starts, or right after a valid folder is saved.
- **File:** `Backup_yyyy-MM-dd_HHmm.bak` in the chosen folder (gzip-compressed SQL). It is written as `.tmp`, verified, then renamed.
- **Verification:** file checks (gzip readable, header, `Dump completed` marker), then a **test restore** into
  `medical_trading_verify` with a row count per table, then the scratch database is dropped. The database account needs
  the grant made by `deploy/mysql/setup-database.ps1`.
- **Retention:** backups of the last N days (default 1 = only the newest). Only `Backup_*.bak` files are ever deleted.
- **Folder missing:** no backup is made anywhere else and nothing is deleted; the automation stops and administrators
  are warned at sign-in until a valid folder is saved.
- **Restore:** verify the file → lock out other users → safety backup `BeforeRestore_*.bak` (never deleted automatically)
  → restore → apply migrations → everyone signs in again. If the restore fails, the safety backup is put back automatically.
- **Settings and log** are kept in `C:\ProgramData\MedicalTrading\backup\` (outside the database, so a restore does not
  change them). Every entry is also in the audit trail.
- **Configuration** (`appsettings.Production.json`, section `Backup`): `MySqlBinDirectory` if the MySQL tools are not under
  `C:\Program Files\MySQL\MySQL Server x.y\bin`; `DataDirectory`; `AttentionAfterHours` (default 24).
- **Network folders:** the API service runs as Local System, which cannot see mapped drive letters (Z:). Use a local or USB drive.

## Method

`mysqldump --single-transaction`: MySQL's native logical backup. It reads a consistent InnoDB snapshot **without
locking tables**, so people keep working during the backup. The file is gzip-compressed SQL, and each backup is
checked for MySQL's `Dump completed` end marker.

## Scripts (in `deploy/backup/`)

| Script | Purpose |
|---|---|
| `backup-database.ps1` | One backup now. `-CopyTo` copies it to a second location. Keeps `-KeepDays`. Logs to `backup.log`. |
| `restore-database.ps1` | Stops the API, takes a **safety backup** of current data, restores the chosen file (the program's `.bak` files or the script's `.sql.gz`), restarts the API. Requires typing the database name to confirm. |
| `register-backup-task.ps1` | Old interim daily Task Scheduler job. Replaced by the in-app backup; do not use both. |

## Additional protection (recommended)

- MySQL binary logs are kept 14 days (`mysql-server-recommended.ini`), which allows point-in-time recovery between daily backups.
- Keep at least one copy **off the Main Computer** (USB disk or another PC). A backup on the same disk is lost together with that disk.
- Test a restore every few months on a spare PC.
