# Plan: Automatic Daily Database Backup (R5)

Status: **approved, implemented and tested by the client 2026-12-15** (Q6 `.bak` and Q7 database only accepted; tested: automatic backup, restore, restore of the safety backup).

Implementation notes (decided during build):
- Backup Now and Restore run in the background on the API; the desktop follows them by polling the status, so long
  operations never hit the HTTP timeout.
- Row counts for the test restore are taken from the dump file itself (§4), so users working during the backup cannot cause a false failure.
- Only an in-process lock is used (§2 step 1): the API is the only program that runs backups; the emergency scripts are used when it is stopped.
- A restore also refuses a backup made by a newer program version (unknown migrations).
- After a successful restore every session ends (tokens issued before the restore are rejected), as §7 requires.
- The emergency `restore-database.ps1` was updated to accept the program's `.bak` files.
- **Bug fixed 2026-12-15:** when the backup log file could not be written (it had been created by an API run as administrator), the
  scheduler did not see that today's backup was attempted and started it every few seconds. The last automatic attempt is now
  also kept in memory, and an unwritable log raises a backup-problem notification to administrators.
Build step 2 (after Settings + Exchange rates, which are done: plan 03).

## 1. Review of what exists

| Item | Finding | Consequence |
|---|---|---|
| Database engine | MySQL 9.7 (InnoDB), database `medical_trading`, accessed only by the API on the Main Computer | Native backup = `mysqldump --single-transaction` (consistent snapshot, no table locks, users keep working) |
| Program on the Main Computer | The **API runs as a Windows service** (`MedicalTradingApi`), always on, even when nobody has the desktop app open | The scheduler belongs **inside the API** as a background service. "When the program starts" = when the service starts (e.g. after the PC boots) |
| Settings screen | **Exists** (plan 03): Company and Exchange rates tabs, guarded by permission | Backup becomes a third tab, guarded by `admin.backup` |
| Foundation scripts | `deploy/backup/*.ps1` + an optional Task Scheduler job | The in-app feature replaces the scheduled job. The scripts stay for emergencies (API won't start) and use the same file naming |

## 2. How it works

```
Desktop (admin, on Main Computer)  ──HTTPS──►  API /api/v1/backup/*  ──►  BackupService ──► mysqldump / mysql
                                                       ▲
                                     BackupScheduler (BackgroundService, inside the API)
```

**Backup (daily and "Backup Now", same code path):**
1. Acquire the single-run lock (an in-process `SemaphoreSlim` plus MySQL `GET_LOCK('mt_backup')`) → a second request gets "A backup is already running".
2. Check the folder exists and is writable (write and delete a test file). If not → §5 *Automation stopped*.
3. `mysqldump --single-transaction --routines --triggers --events` → gzip → `Backup_2026-12-15_2000.tmp`.
4. **Verify** (see §4). On failure: delete the `.tmp`, keep the previous backup, log, warn.
5. Rename `.tmp` → `Backup_2026-12-15_2000.bak`.
6. Retention (Q2): keep the backups of the last **N days** (setting, default **1** = only the newest backup, exactly as requested).
   Within one day only the newest backup is kept. The new backup is never deleted. Only files matching
   `^Backup_\d{4}-\d{2}-\d{2}_\d{4}\.bak$` are considered; nothing else is ever deleted (safety backups are named `BeforeRestore_*`).
7. Write the log entry (§6).

**Schedule:** the scheduler computes the next run from *Daily Backup Time* in the **Main Computer's local time**, sleeps until then, and
wakes early when an administrator changes the time or folder (takes effect immediately, no restart).
**Missed backup:** at service start, and after the folder is fixed, if today's scheduled time has passed and there is no successful
*Automatic* backup since that time, run it now.

## 3. File format

The `.bak` file is a **gzip-compressed MySQL SQL dump** (MySQL has no `.bak` format of its own; the name follows the requirement).
It can be restored by the app or by `deploy/backup/restore-database.ps1`.

## 4. Verification ("valid and restorable")

MySQL has no built-in command that verifies a dump file, so I propose two levels:

1. **Always:** mysqldump exit code 0, file size > 0, a full gzip read succeeds (detects corruption), and the `-- Dump completed` end marker is present (detects truncation).
2. **Test restore (every backup, Q3):** restore the file into a scratch database `medical_trading_verify`, compare row counts of every table
   with the snapshot, then drop it. This is the only real proof that the file restores. For a database of this size it takes seconds to a minute.
   It needs one extra MySQL grant (`medical_trading_verify.*`): `deploy/mysql/setup-database.ps1` is updated to grant it.

## 5. Folder problems → automation stops

If the folder is missing or not writable at run time: no backup anywhere else, nothing deleted, status = **Stopped – Backup folder not found**,
log entry, and a warning with a **Change Backup Folder** button. This warning is shown every time an administrator opens the app on the Main Computer
until a valid folder is saved. Saving a valid folder restarts the automation and immediately runs a missed backup if needed.

## 6. Where settings and the log are stored

Restoring a backup **replaces the database**. If the backup settings and log lived in the database, a restore would bring back an old folder path and an old
history. Therefore:

- Backup settings (folder, time) and the backup log → `C:\ProgramData\MedicalTrading\backup\` (`backup-settings.json`, `backup-log.jsonl`)
  on the Main Computer, outside the database. They survive restores.
- Every entry is **also** written to the normal audit trail for searching.

Log entry: date/time, type (Automatic / Manual / Restore / SettingChanged), status, file name, size, duration, user, error,
and old/new value for setting changes.

## 7. Restore

1. The admin opens Settings → Backup → **Restore**. A list shows the backup in the folder (name, date, time, size) plus **Browse…** for another file on the Main Computer.
2. The file is verified (§4). If it is invalid: stop, nothing changes.
3. Warning: "All current data will be replaced". The admin types the confirmation word shown on screen (Q5):
   `RESTORE` or `استعادة` (either is accepted, whatever the UI language). The Restore button stays disabled until it matches.
4. The API enters **maintenance mode**: all other users get "System under maintenance" and are signed out; new sign-ins are refused.
5. **Safety backup** `BeforeRestore_2026-12-15_1430.bak` is created (never deleted by the automation).
6. The dump is restored into `medical_trading` (each table is dropped and recreated from the dump), then **pending migrations are applied**.
   This lets a backup from an older program version work with the current version.
7. Caches are cleared and maintenance mode ends. The admin signs in again. The result is logged.

## 8. User interface (Settings → Backup, administrators only)

Current folder · **Change Backup Folder** · Daily Backup Time (time picker, default 20:00) · next scheduled backup ·
**Backup Now** (progress + result) · **Restore** · status *Running* / *Stopped (reason)* · last backup (date, time, status, file).
Start-up warning (admins on the Main Computer) if the automation is stopped, the last backup failed, or there has been no successful backup for more than 1 day.

New permission: `admin.backup` (already reserved in the foundation).

**Main Computer only (Q1).** Changing the folder, the time or the retention, **Backup Now** and **Restore** work only when the desktop app runs on
the Main Computer; the folder picker then shows the Main Computer's own folders. Admins on other PCs see the status, the last backup and the
log, with the note "Backup settings can be changed only on the Main Computer". The API enforces this too: those endpoints accept only
requests that come from the Main Computer itself (the caller's address is loopback or one of the server's own addresses), otherwise 403.

## 9. Questions

| # | Question | My recommendation |
|---|---|---|
| # | Answer (2026-12-15) |
|---|---|
| Q1 | **Main Computer only**, enforced by the API as well (§8). |
| Q2 | **Setting "keep last N days", default 1** (§2 step 6). Recommend an external/USB drive as the folder. |
| Q3 | **Test-restore every backup** (§4). |
| Q4 | Settled by plan 03 (Company tab: name, phones, locations, logo, additional data; one company per database). |
| Q5 | **Type a confirmation word**: `RESTORE` / `استعادة` (§7). |
| Q6 | Proposed: **yes**, `.bak` for the compressed SQL file. *Confirm with the plan approval.* |
| Q7 | Proposed: **database only**, no application logs. *Confirm with the plan approval.* |

Original questions:

| # | Question | My recommendation |
|---|---|---|
| Q1 | The folder must be on the Main Computer. Should the Backup section be **usable only when the desktop app runs on the Main Computer** (the folder picker then shows the Main Computer's own folders)? Admins on other PCs would see the status only. | Yes: simplest and matches "runs only on the main computer" |
| Q2 | **Keeping only one backup** means that if a mistake (deleted data, a wrong stock count) is noticed two days later, there is no older copy to go back to. Keep only the latest as requested, or allow a setting "keep last N days" (default 1)? | Allow N, default 1. Also recommend an external/USB drive as the folder. |
| Q3 | Accept the **test restore** verification (§4, level 2) on every backup? | Yes |
| Q4 | The Settings screen does not exist yet. Which company / agency details belong on it (name, address, phones, logo…)? Is there one company with several agencies (POS §11.2), each with its own header? | Decide together with the POS plan |
| Q5 | Restore confirmation: typing a word (e.g. `RESTORE` / `استعادة`) or re-entering the admin password? | Re-enter admin password |
| Q6 | Is the `.bak` extension acceptable for a compressed SQL file (§3)? | Yes |
| Q7 | Should the backup also include the application logs, or the database only? | Database only |
