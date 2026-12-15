# Development setup

## Prerequisites (already present on the current development PC)

| Tool | Version | Check |
|---|---|---|
| .NET SDK | 10.0.x | `dotnet --list-sdks` |
| MySQL Server | 9.7 (port 3306) | `Get-Service MySQL97` |
| IDE | Visual Studio 2026 / VS 2022 17.14+ / Rider / VS Code + C# Dev Kit | |

## First run

```powershell
dotnet tool restore                      # installs dotnet-ef (pinned in dotnet-tools.json)
.\deploy\mysql\setup-database.ps1        # creates medical_trading, mt_app, mt_backup; stores secrets in user-secrets
dotnet run --project src\MedicalTrading.Api
dotnet run --project src\MedicalTrading.Desktop
```

- API docs (development only): http://localhost:5080/scalar
- First sign-in: `admin` / `Admin12345`. You must change the password at first sign-in.
- To test from another PC on the LAN, run the API with the "LAN test" profile:
  `dotnet run --project src\MedicalTrading.Api --launch-profile "MedicalTrading.Api (LAN test)"`, then allow port 5080 in the firewall.

## Where configuration lives

| Setting | Development | Production (Main Computer) |
|---|---|---|
| DB connection string, JWT key | `dotnet user-secrets` (API project) | `C:\MedicalTrading\Api\appsettings.Production.json` |
| Other API settings | `appsettings.json`, `appsettings.Development.json` | same + Production file |
| Client server address, language | `src\MedicalTrading.Desktop\appsettings.json` | same file next to the exe; the user's choice in `%LOCALAPPDATA%\MedicalTrading\client-settings.json` |

## Database migrations

```powershell
# after changing entities/configurations:
dotnet ef migrations add <DescriptiveName> --project src/MedicalTrading.Infrastructure --startup-project src/MedicalTrading.Infrastructure --output-dir Persistence/Migrations
# review the generated SQL:
dotnet ef migrations script --idempotent --project src/MedicalTrading.Infrastructure --startup-project src/MedicalTrading.Infrastructure
```
The API applies pending migrations at start-up (`Database:ApplyMigrationsOnStartup`).

## Coding conventions

- Nullable reference types are on; nullable warnings fail the build.
- Package versions live only in `Directory.Packages.props`.
- New UI text: add the key to **both** `Strings.ar.xaml` and `Strings.en.xaml`, and use `{DynamicResource Key}`.
- Controllers stay thin. Business rules go in `Application`. Persistence details go in `Infrastructure`.
- Throw `ValidationException` / `BusinessRuleException` / `ConflictException` / `NotFoundException` for expected failures.
