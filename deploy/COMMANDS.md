# Commands: connecting the database to the application

How the pieces connect:

```
Desktop app ──(http://localhost:5080)──► API ──(connection string)──► MySQL 9.7 (127.0.0.1:3306, database medical_trading)
```

The **desktop app never connects to MySQL**. Only the **API** needs the database connection string.
The desktop app only needs the API's address.

Run every command from the repository root in **PowerShell**:

```powershell
cd "C:\Users\DELL\Desktop\bussins_projects\يوسف توكيلات طبيه"
```

---

## Part 1: Development PC (this computer)

### Step 1: Check that MySQL is running

```powershell
Get-Service MySQL97                      # Status must be "Running"
Test-NetConnection 127.0.0.1 -Port 3306  # TcpTestSucceeded : True
```

If it is stopped:

```powershell
Start-Service MySQL97                    # needs PowerShell "Run as administrator"
```

### Step 2: Create the database, the app account and the secrets (one command)

```powershell
.\deploy\mysql\setup-database.ps1
```

- It asks for the **MySQL root password** (the one chosen when MySQL was installed).
- It creates:
  - database `medical_trading` (utf8mb4)
  - account `mt_app` (used by the API, rights on `medical_trading` only)
  - account `mt_backup` (read-only, for backups)
- It generates random passwords and stores the connection string and a JWT signing key in the API's
  **user-secrets** (outside the project folder, never committed to git).
- It is safe to run again: data is kept and the account passwords are replaced.

If Windows blocks the script ("running scripts is disabled on this system"):

```powershell
powershell -ExecutionPolicy Bypass -File .\deploy\mysql\setup-database.ps1
```

### Step 3: Check what was stored

```powershell
dotnet user-secrets list --project src\MedicalTrading.Api
```

You should see two entries:

```
ConnectionStrings:MainDatabase = Server=127.0.0.1;Port=3306;Database=medical_trading;User=mt_app;Password=...;
Jwt:SigningKey = ...
```

### Step 4: Start the API (it creates the tables automatically)

```powershell
dotnet run --project src\MedicalTrading.Api
```

On first start the API:
1. applies the database migrations (creates the tables),
2. creates the `Administrator` role and the `admin` user.

Wait for the line `Now listening on: http://localhost:5080`. Leave this window open.

### Step 5: Check the API and the database connection

In a **second** PowerShell window:

```powershell
Invoke-RestMethod http://localhost:5080/health            # -> Healthy
Invoke-RestMethod http://localhost:5080/api/v1/system/info # -> databaseOnline : True
```

Or open in a browser: http://localhost:5080/scalar (interactive API documentation, development only).

### Step 6: Start the desktop app

```powershell
dotnet run --project src\MedicalTrading.Desktop
```

Sign in with **`admin` / `Admin12345`**. You will be asked to choose a new password.

> If you get *"file is locked by MedicalTrading.Desktop"*, an older copy of the app is still open: close it first.

### Step 7 (optional): Look inside the database

```powershell
& "C:\Program Files\MySQL\MySQL Server 9.7\bin\mysql.exe" -u root -p medical_trading
```

```sql
SHOW TABLES;
SELECT id, user_name, full_name, is_active, must_change_password FROM users;
SELECT timestamp_utc, user_name, action, entity_type, client_machine FROM audit_logs ORDER BY id DESC LIMIT 20;
EXIT;
```

You can also connect with **MySQL Workbench** (`127.0.0.1`, port `3306`, user `root`).

---

## Part 2: Manual setup (without the script)

Use this only if the script cannot be used.

**1. Create the database and the account** (replace `CHOOSE_A_STRONG_PASSWORD`):

```powershell
& "C:\Program Files\MySQL\MySQL Server 9.7\bin\mysql.exe" -u root -p
```

```sql
CREATE DATABASE IF NOT EXISTS medical_trading CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
CREATE USER IF NOT EXISTS 'mt_app'@'localhost' IDENTIFIED BY 'CHOOSE_A_STRONG_PASSWORD';
CREATE USER IF NOT EXISTS 'mt_app'@'127.0.0.1' IDENTIFIED BY 'CHOOSE_A_STRONG_PASSWORD';
GRANT SELECT, INSERT, UPDATE, DELETE, CREATE, ALTER, DROP, INDEX, REFERENCES, CREATE TEMPORARY TABLES,
      LOCK TABLES, EXECUTE, CREATE VIEW, SHOW VIEW, CREATE ROUTINE, ALTER ROUTINE, TRIGGER
  ON medical_trading.* TO 'mt_app'@'localhost', 'mt_app'@'127.0.0.1';
FLUSH PRIVILEGES;
EXIT;
```

**2. Give the connection string and a signing key to the API:**

```powershell
dotnet user-secrets set --project src\MedicalTrading.Api "ConnectionStrings:MainDatabase" "Server=127.0.0.1;Port=3306;Database=medical_trading;User=mt_app;Password=CHOOSE_A_STRONG_PASSWORD;"
dotnet user-secrets set --project src\MedicalTrading.Api "Jwt:SigningKey" "PUT-ANY-RANDOM-TEXT-OF-AT-LEAST-32-CHARACTERS-HERE"
```

Then continue with Part 1, Step 4.

---

## Part 3: Main Computer (production)

Run in **PowerShell as administrator**, after copying the `deploy` folder and the published API (`.\deploy\publish.ps1` → `artifacts\api`):

```powershell
# 1. Database + accounts. Credentials go to C:\MedicalTrading\Config (Administrators/SYSTEM only).
.\deploy\mysql\setup-database.ps1 -Environment Production

# 2. Install the API as a Windows service. It writes appsettings.Production.json with the connection string.
.\deploy\main-computer\install-api.ps1 -PublishDirectory .\artifacts\api

# 3. Check
Get-Service MedicalTradingApi
Get-Content C:\MedicalTrading\Logs\Api\api-*.log -Tail 50   # first admin password: search for "FIRST RUN"
```

On each **client PC**: open the app → **Server settings** (إعدادات الخادم) → enter the address printed by the install script
(for example `https://MAIN-PC:5443/`) and the certificate thumbprint → **Test connection** → **Save**.

---

## Part 4: Common changes

| I want to… | Command |
|---|---|
| Change the DB password used by the API (dev) | Run `.\deploy\mysql\setup-database.ps1` again |
| Point the API at another port / database (dev) | `dotnet user-secrets set --project src\MedicalTrading.Api "ConnectionStrings:MainDatabase" "Server=127.0.0.1;Port=3306;Database=medical_trading;User=mt_app;Password=...;"` |
| Use the MySQL 8.0 instance instead (port 7760) | `.\deploy\mysql\setup-database.ps1 -Port 7760 -MySqlBin "C:\Program Files\MySQL\MySQL Server 8.0\bin"` |
| See SQL statements sent to MySQL | In `src\MedicalTrading.Api\appsettings.Development.json` set `"Microsoft.EntityFrameworkCore.Database.Command": "Information"` |
| Start again with an empty database (dev only, deletes all data) | In mysql: `DROP DATABASE medical_trading;` then run `setup-database.ps1` and start the API |
| Make a backup now | `.\deploy\backup\backup-database.ps1` |
| Remove all dev secrets | `dotnet user-secrets clear --project src\MedicalTrading.Api` |

---

## Part 5: Troubleshooting

| Message | Cause / fix |
|---|---|
| `Connection string 'ConnectionStrings:MainDatabase' is not configured` | Step 2 was not run (or it failed). Run `setup-database.ps1`. Check with `dotnet user-secrets list --project src\MedicalTrading.Api`. |
| `Jwt:SigningKey is missing or shorter than 32 characters` | Same as above, or set it manually (Part 2). |
| `Access denied for user 'root'` (setup script) | Wrong root password. If forgotten, reset it with MySQL's documented recovery procedure, or use the MySQL Installer → *Reconfigure*. |
| `Access denied for user 'mt_app'` (API log) | The stored password no longer matches. Run `setup-database.ps1` again. |
| `Unable to connect to any of the specified MySQL hosts` | MySQL is stopped, or the port is wrong: `Get-Service MySQL97`, `Test-NetConnection 127.0.0.1 -Port 3306`. |
| `Database not reachable yet (attempt x/12)` | The API waits up to 2 minutes for MySQL to start. Start the MySQL service. |
| Desktop: "تعذر الاتصال بالخادم" / "Cannot reach the server" | The API is not running (Step 4), or the server address in **Server settings** is wrong (dev: `http://localhost:5080/`). |
| Desktop status bar is red but the API is running | The API cannot reach the database: check `Invoke-RestMethod http://localhost:5080/api/v1/system/info`. |
| `running scripts is disabled on this system` | `powershell -ExecutionPolicy Bypass -File <script>.ps1` |

Logs:
- API (dev): `src\MedicalTrading.Api\logs\`
- API (production): `C:\MedicalTrading\Logs\Api\`
- Desktop: `%LOCALAPPDATA%\MedicalTrading\logs\`
