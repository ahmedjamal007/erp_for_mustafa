# Backup and recovery

> **Status:** The client asked for an in-app **Automatic Daily Backup** feature (Settings → Backup), with a daily
> time, Backup Now, Restore, and keeping only the latest backup. Its plan is in
> [plans/01-backup-feature-plan.md](plans/01-backup-feature-plan.md) and awaits approval. Once it is built it replaces the
> scheduled task below. The PowerShell scripts remain as the **emergency tool** for when the API itself cannot start.

## Method

`mysqldump --single-transaction`: MySQL's native logical backup. It reads a consistent InnoDB snapshot **without
locking tables**, so people keep working during the backup. The file is gzip-compressed SQL, and each backup is
checked for MySQL's `Dump completed` end marker.

## Scripts (in `deploy/backup/`)

| Script | Purpose |
|---|---|
| `backup-database.ps1` | One backup now. `-CopyTo` copies it to a second location. Keeps `-KeepDays`. Logs to `backup.log`. |
| `restore-database.ps1` | Stops the API, takes a **safety backup** of current data, restores the chosen file, restarts the API. Requires typing the database name to confirm. |
| `register-backup-task.ps1` | Interim daily Task Scheduler job (until the in-app feature exists). |

## Additional protection (recommended)

- MySQL binary logs are kept 14 days (`mysql-server-recommended.ini`), which allows point-in-time recovery between daily backups.
- Keep at least one copy **off the Main Computer** (USB disk or another PC). A backup on the same disk is lost together with that disk.
- Test a restore every few months on a spare PC.
