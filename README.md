# TAWKEELI (توكيلي): Medical Trading Management System

Brand assets: [docs/brand/app_logo.png](docs/brand/app_logo.png) (logo sheet); the app's icon and logo images are cut from it into
`src/MedicalTrading.Desktop/Assets`.

Desktop management system for a medical supplies & equipment trading company:
inventory, suppliers & purchases, point of sale, customers & debts, cash/cheques/banks,
users & permissions, and reports. Runs entirely on the company LAN, with no cloud dependency.

```
 Client PCs (WPF desktop app) ──HTTPS over LAN──►  Main Computer
                                                   ├─ Medical Trading API (Windows service)
                                                   └─ MySQL 9.7 (local only, never exposed to the LAN)
```

| Item | Choice |
|---|---|
| Runtime | .NET 10 (LTS, supported until Nov 2028) |
| Desktop | WPF + built-in Fluent theme, MVVM (CommunityToolkit.Mvvm), Arabic RTL / English |
| API | ASP.NET Core Web API, JWT sign-in, permission-based authorization |
| Database | MySQL 9.7 via EF Core 10 (Oracle `MySql.EntityFrameworkCore`), code-first migrations |
| Excel | ClosedXML (real .xlsx: numbers stay numbers) |
| Logging | Serilog rolling files (API and each desktop client) + database audit trail |

## Quick start (development)

```powershell
# 1. Create the database + accounts (asks for the MySQL root password once)
.\deploy\mysql\setup-database.ps1

# 2. Run the API (applies migrations, creates the "admin" user, opens http://localhost:5080/scalar)
dotnet run --project src\MedicalTrading.Api

# 3. In a second terminal, run the desktop app
dotnet run --project src\MedicalTrading.Desktop
```
Sign in as `admin` / `Admin12345` (development only). You will be asked to change the password.

```powershell
dotnet build MedicalTrading.slnx            # build everything
dotnet test --solution MedicalTrading.slnx  # run the tests
```

## Documentation

| Document | Contents |
|---|---|
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Layers, projects, module conventions, security, data integrity |
| [deploy/COMMANDS.md](deploy/COMMANDS.md) | Step-by-step commands: connect the database to the app (dev + Main Computer) |
| [docs/DEVELOPMENT-SETUP.md](docs/DEVELOPMENT-SETUP.md) | Developer machine setup, migrations, conventions |
| [docs/DEPLOYMENT-LAN.md](docs/DEPLOYMENT-LAN.md) | Installing the Main Computer and connecting client PCs |
| [docs/BACKUP-RECOVERY.md](docs/BACKUP-RECOVERY.md) | Backup and restore |
| [docs/REQUIREMENTS-LOG.md](docs/REQUIREMENTS-LOG.md) | Every requirement received, and its status |
| [docs/FEATURE-VIDEOS.md](docs/FEATURE-VIDEOS.md) | Remotion explainer videos for POS features |
| [docs/plans/](docs/plans/) | Implementation plans awaiting approval |
