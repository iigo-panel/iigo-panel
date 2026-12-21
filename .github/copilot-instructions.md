# IIGO Panel – Copilot Instructions

## Project Overview

IIGO Panel is a self-hosted Blazor Server application (Interactive Server render mode) for managing IIS on Windows Server 2012+. It runs as a Windows Service. The Windows host targets `net10.0-windows8.0`; the shared core (`IIGO.Core`) targets `net10.0` so the Linux edition (separate `iigo-panel-linux` repo, which includes this one as a submodule) can use it.

**Solution file:** `IIGO/IIGO.slnx`

## Build Commands

```powershell
# Restore dependencies
dotnet restore IIGO\IIGO.slnx

# Build (CI uses MSBuild, not dotnet build)
msbuild IIGO\IIGO.slnx /verbosity:minimal

# Add an EF Core migration
dotnet ef migrations add <MigrationName> --project IIGO.Core --startup-project IIGO
```

There are no automated tests in this repository.

Visual Studio must run as Administrator for full IIS/Windows feature access during development.

## Architecture

The solution has these projects:

- **`IIGO.Core/`** – Razor class library shared by the Windows and Linux editions: sign-in and the account pages, users, roles, settings, API keys and scopes, the audit log, notification services, monitor base classes, the layout and shared components, the data layer and migrations, and the plugin API. Must not use Windows-only APIs. `RootNamespace` is `IIGO`, so types keep the namespaces they had before the split. Its `wwwroot` is served at the site root (`StaticWebAssetBasePath` is `/`).
- **`IIGO/`** – The Windows host: IIS, app pools, Windows Firewall, Task Scheduler, Windows services, Windows Update, system status, and their pages and API controllers. `Program.cs` calls `IigoCore.AddIigoCore` and `IigoCore.UseIigoCore`; `WindowsEdition.cs` holds what the edition adds (features, API areas, sidebar links, Settings sections, default settings). `Properties/TypeForwarders.cs` forwards the types that moved to `IIGO.Core`, so plugins built against `IIGO` still load.
- **`Microsoft.Web.Administration/`** – Bundled custom fork of the Microsoft.Web.Administration library used to interact with IIS
- **`Microsoft.Web.Configuration.AppHostFileProvider/`** – Companion config provider for the above
- **`IIGO.Config/`** – Windows Forms tool that sets the Kestrel HTTPS endpoint and certificate in `appsettings.json` and starts/stops/restarts the `IIGOPanel` service. Runs elevated; the installer publishes it as a single self-contained exe next to `IIGO.exe`.

### Key Subsystems

**IIS Management**  
`IISService` wraps `IISWrapper` (class in `IIGO/IISWrapper/IISWrapper.cs`), which calls into the local `Microsoft.Web.Administration` project (not the NuGet package). All IIS interactions (sites, app pools, bindings) go through `IISService` → `IISWrapper` → `ServerManager`.

**Authorization**  
Feature-based authorization is layered on top of ASP.NET Identity roles:
- `Feature` (static class of string constants) defines all permission keys.
- Each edition passes its feature list in `IigoHostOptions.Features` (`WindowsEdition.Options` on Windows). Each feature, and each plugin feature, is registered as an ASP.NET authorization policy in `IigoCore.AddIigoCore`.
- `FeatureAuthorizationHandler` grants access if the user is in the `Administrator` role (bypasses DB check) or if a `RolePermission` row exists for the user's role and the required feature.
- New pages must use `@attribute [Authorize(Policy = Feature.XYZ)]`.

**Messenger Services (Notifications)**  
All notification providers (SMTP, SendGrid, Discord, Slack, AWS SES/SNS, Postmark, Google Chat) implement `IMessengerService` and are registered as scoped services. The active provider is resolved at runtime by name via the `ServiceResolver` delegate:
```csharp
var resolver = serviceProvider.GetRequiredService<ServiceResolver>();
var svc = resolver("SMTPService"); // matches IMessengerService.ServiceName
```
New messenger services must extend `ServiceBase` and implement `IMessengerService`. Each service has both a `ServiceName` (human-readable label) and a `ServiceIdentifier` (the class name, e.g. `nameof(SMTPService)`). The active service name is stored in `ConfigSetting` under key `"MessengerService"`.

**Configuration / Settings**  
App settings are stored in the `ConfigSetting` SQLite table (key/value pairs). `ServiceBase.GetSetting()` reads a setting and auto-creates it with a default if missing. Shared defaults are applied in `InstallInitialSettings` in `IIGO.Core/Hosting/IigoCore.cs`; Windows defaults in `WindowsEdition.SeedSettings`.

**Database**  
SQLite via EF Core. The DB path (`~/Data/cpdata.db`) is resolved relative to the app base directory. EF migrations run automatically on startup (`context.Database.Migrate()`). Migrations live in `IIGO.Core/Migrations`, so both editions share one schema. Add new migrations with the command above.

**Windows Service / Event Log**  
The app registers itself as a Windows Service (`"IIGO Panel Service"`). Errors and significant events are written to the Windows Event Log under source/log name `"IIGO"`. Use `EventLog.WriteEntry(WindowsConstants.EventLogSource, ...)` for error logging in Windows services. Shared code in `IIGO.Core` logs through `ILogger` only.

## Key Conventions

- **Blazor pages** live in `IIGO.Core/Components/Pages/` when every edition has them, and in `IIGO/Components/Pages/` when they're Windows-only. Always add `@rendermode InteractiveServer` and the appropriate `[Authorize]` attribute.
- **UI component library** is [Blazor.Bootstrap](https://docs.blazorbootstrap.com/). Use its `ConfirmDialog`, alert, grid, and other components rather than building custom equivalents.
- **Roles:** Two built-in roles: `Administrator` (full access) and `Manager` (configurable per-feature via `RolePermission`). Administrators bypass all feature checks.
- **Authorization patterns:** Pages use either `[Authorize(Policy = Feature.XYZ)]` (for Manager-configurable feature gating) or `[Authorize(Roles = "Administrator")]` / `[Authorize(Roles = "Administrator,Manager")]` for hard-coded role requirements. In-page action buttons are additionally gated in Razor markup via `@inject IHttpContextAccessor httpContextAccessor` and `httpContextAccessor.HttpContext!.User.IsInRole("Administrator")`.
- **Adding a feature:** Define a new `const string` in `Feature` (in `IIGO.Core`), add it to the edition's list (`Feature.All` for Windows), authorize pages with it, and add it to `DefaultManagerFeatures` in `WindowsEdition.cs` if the Manager role should get it on new installs.
- **Moving a public type to `IIGO.Core`:** keep its namespace and add a `TypeForwardedTo` line to `IIGO/Properties/TypeForwarders.cs`.
- **`~\` path prefix** is resolved relative to `AppDomain.CurrentDomain.BaseDirectory` using the `MapPath()` extension in `Services/Extensions.cs` (e.g., `AppDomain.CurrentDomain.MapPath("~\\Data\\cpdata.db")`). `~/` works too, and either separator is converted for the current OS.
- **Nullable reference types** are enabled project-wide (`<Nullable>enable</Nullable>`).
- **`SafeFireAndForget()`** (from `AsyncAwaitBestPractices`) is used for fire-and-forget async calls (e.g., `InstallInitialSettings`).
- **`ex.Demystify()`** (from `Ben.Demystifier`) is used when logging exceptions to improve stack trace readability.
- The CI workflow (`dotnet.yml`) runs on `windows-2025-vs2026` runners; the project requires Windows due to IIS and COM interop dependencies (including a COM reference to `WUApiLib` for Windows Update).
