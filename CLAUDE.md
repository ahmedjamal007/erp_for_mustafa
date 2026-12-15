# Working on this repository

- Read docs/ARCHITECTURE.md before changing structure. Read docs/REQUIREMENTS-LOG.md for what the client asked.
- Process (client's rule): ONE module at a time: discuss requirements → plan (docs/plans) → approval → DB design →
  logic → implementation → tests → review. Never assume a business workflow; ask.
- Layers: Desktop → ApiClient → (HTTP) → Api → Application → Domain; Infrastructure implements Application
  abstractions. Desktop never references Application/Infrastructure/Domain. Contracts is the only shared DTO library.
- Every new module: Domain/<Module>, Application/<Module>, Infrastructure/Persistence/Configurations/<Module>,
  Api/Controllers/<Module>, Desktop/Modules/<Module>, permissions in Contracts/Security/Permissions.cs,
  routes in Contracts/ApiRoutes.cs, UI strings in BOTH Resources/Strings.ar.xaml and Strings.en.xaml.
- Money = decimal (default precision 18,4). Timestamps = UTC. Business records = AuditableEntity (+ ISoftDeletable).
- Stock / balance changes must happen in one DB transaction with row locks (SELECT ... FOR UPDATE).
- POS features need a rendered Remotion video (docs/FEATURE-VIDEOS.md); Remotion lives only in videos/.
- Build: `dotnet build MedicalTrading.slnx`; test: `dotnet test --solution MedicalTrading.slnx`;
  migration: `dotnet ef migrations add <Name> --project src/MedicalTrading.Infrastructure --startup-project src/MedicalTrading.Infrastructure --output-dir Persistence/Migrations`
