# IIGO Panel

Self-hosted ASP.NET application using Blazor. Designed to work on Windows Server 2012 and newer.

Windows Server 2012 may require installing Microsoft Visual C++ 2015-2022 Redistributable:

* [VC 2015 x64](https://aka.ms/vs/17/release/vc_redist.x64.exe)
* [VC 2015 x86](https://aka.ms/vs/17/release/vc_redist.x86.exe)

[Join Discord](https://discord.gg/cKqN9wa2d9)

## Installing

Run `IIGO Panel.msi` as an administrator. It installs the panel to `C:\Program Files\IIGO Panel` (you can pick another folder), registers the `IIGO` event log, and installs and starts the `IIGOPanel` Windows service. The service runs as LocalSystem, starts with Windows, and restarts itself if it stops unexpectedly.

The last page of the installer offers to open IIGO Panel Configuration so you can set the HTTPS endpoint (see [HTTPS](#https)). The box is ticked for new installs and unticked for upgrades.

To upgrade, run the newer `IIGO Panel.msi`. It stops the service, replaces the program files in the same folder, and starts the service again. The service itself is never removed. If the upgrade fails or is cancelled, the previous version is put back. These are kept:

* The `Data` folder (database and encryption keys).
* `appsettings.json`, including your HTTPS endpoint. A new version never overwrites it, so add any new settings by hand.

Uninstalling removes the service and program files but leaves `Data` and `appsettings.json` behind, so a reinstall picks up where you left off. Delete the folder yourself to remove everything.

The installer lets only SYSTEM and Administrators change the install folder, wherever you put it, and limits the `Data` folder to them entirely. The service runs as LocalSystem, so an account that could change its program files, `appsettings.json` or plugins could take over the server. The keys in `Data` are protected for the machine, so any account that can read them could decrypt stored secrets.

If you copy or unzip the panel instead of installing it, set those permissions yourself. At startup the panel checks its folder, `appsettings.json`, `Plugins` and `Data`, and writes an error (event 2014) to the `IIGO` event log naming any other account that has access.

If you set the panel up as a service by hand before, remove that service first (`sc.exe delete "<service name>"`), and point the installer at the same folder to keep your data.

To build the installer, run this from a Visual Studio Developer prompt (the panel's COM reference needs Visual Studio's MSBuild). The package is written to `IIGO.Installer\bin\Release\IIGO Panel.msi`:

```
msbuild IIGO.Installer\IIGO.Installer.wixproj -restore /p:Configuration=Release
```

The MSI version comes from `IIGO.exe`'s file version. Pre-release builds all share `1.0.0.0`, so the installer lets a package replace an install of the same version.

## Getting Set Up

Modify `appsettings.json` as necessary if default settings need to be changed.

Visual Studio must run as Administrator for full testing/development (some features will work as limited user, but websites, app pools, system updates in particular have to be admin).

When the database has no users yet, the panel creates an administrator named `admin` with a random password. It writes the password to `Data\initial-passwords.txt` in the install folder. Only SYSTEM and Administrators can read `Data`, so open the file from an elevated editor, or in File Explorer and accept the permission prompt.

The password must be changed at the first sign-in; nothing else in the panel can be used until it is. The panel then deletes the file. The account is only created on an empty database, so deleting it later is permanent.

Earlier versions created `admin` (and `manager`) with a password printed in this README. If an account still has that password after an upgrade, the panel replaces it at startup with a random one, writes it to the same file, and logs event 2005.

`admin` is the first name anyone guesses. Five wrong passwords lock an account for 15 minutes, so someone who knows the name can keep it locked. Once you are set up, rename it on the Users page, or add another administrator and delete it.

## HTTPS

The panel is designed to be reachable from the Internet, so the sign-in cookie is only sent over HTTPS. Sign-in will not work over plain HTTP, and the service logs an error at startup if no HTTPS endpoint is configured.

The easiest way to set the endpoint is IIGO Panel Configuration (`IIGO.Config.exe` in the install folder, also on the Start menu). It asks for administrator rights. Pick the address and port, then a certificate from the local machine's Personal or Web Hosting store, or a `.pfx` file. **Save and restart service** writes `appsettings.json` (the previous copy is kept as `appsettings.json.bak`), restarts `IIGOPanel`, and checks that the panel answers on the new port. If the service stops instead, it shows the error from the `IIGO` event log. Settings it doesn't manage, and other Kestrel endpoints, are left as they were, but comments in the file are not kept.

Kestrel finds store certificates by subject name and uses the one that expires last, so a renewed certificate with the same name is picked up on the next restart. Certificates that aren't trusted (self-signed, for example) need "Allow an invalid certificate". A `.pfx` password is stored in `appsettings.json` as plain text. When the configuration program saves one, it limits `appsettings.json` and `appsettings.json.bak` to SYSTEM and Administrators. If you add a password by hand, set those permissions yourself; the panel logs event 2014 at startup when other accounts can read the file. A certificate from the store needs no password and is safer.

To set it by hand, add a Kestrel endpoint to `appsettings.json` with a certificate from the local machine store (or a `.pfx` file), for example on port 8443:

```json
"Kestrel": {
  "Endpoints": {
    "Https": {
      "Url": "https://*:8443",
      "Certificate": {
        "Subject": "panel.example.com",
        "Store": "My",
        "Location": "LocalMachine"
      }
    }
  }
}
```

Alternatively, run the panel behind a reverse proxy that terminates TLS and forwards the client address.

### Behind Cloudflare or another proxy

Pick the proxy under **Settings > Security > Reverse proxy**. Requests from it then take the client's address and scheme from its headers, so sign-in limits, lockouts and the audit log see the client instead of the proxy. Requests from any other address are left alone, so their headers can't be forged.

- **None**: the panel is reached directly. Forwarded headers are ignored.
- **Cloudflare**: trusts Cloudflare's published IP ranges (built into the panel) and reads `CF-Connecting-IP`. The default for new installs; updated installs stay on None until you change it.
- **Other**: trusts the addresses and CIDR ranges you enter and reads `X-Forwarded-For`.

Changes apply without a restart. To override the page, for example after entering a wrong list, add this to `appsettings.json`; the page then shows the setting as read-only:

```json
"TrustedProxy": {
  "Mode": "Other",
  "Addresses": "10.0.0.5, 192.168.10.0/24"
}
```

`Mode` is `None`, `Cloudflare` or `Other`. `Addresses` is only used with `Other`.

Sign-in is limited to 10 attempts per minute per address, and an account is locked for 15 minutes after 5 failed attempts. Passwords must be at least 12 characters.

Set the host names the panel is reached on, so requests with a forged `Host` header are rejected. Type them in **Host names** in IIGO Panel Configuration, or set `AllowedHosts` in `appsettings.json` (for example `"AllowedHosts": "panel.example.com;localhost"`). The default answers to any name. With names listed, the panel refuses requests made by IP address or any other name, so include `localhost` if you open the panel on the server itself.

## Settings

The Settings page (Administration > Settings) holds sign-in security and the settings for each notification service. Users whose role has the `View Settings` feature can see it; only administrators can change it.

Two-factor authentication can be required for administrators or for everyone. Users it applies to are sent to set up an authenticator app before they can use the panel, and can't turn 2FA off. It is off by default, so turn it on once the first administrator is set up. Turning 2FA off, resetting an authenticator and making new recovery codes all ask for the user's password again. API keys are not affected.

Email goes through one service, picked from the Email card's dropdown (SMTP, SendGrid, Postmark or Amazon SES). Monitors that send email use whichever service is picked there. Each notification service has a "Send test message" button that uses its saved settings and shows the error if sending fails. Choose which services each monitor sends through on the monitor's own page.

## Secrets and keys

Notification secrets (the SMTP password, SendGrid and Postmark keys, AWS secret keys, and Discord, Slack and Google Chat webhook URLs) are encrypted before they're stored in the database. So are simple-acme's **Secret arguments** in the Certificates settings: put keys and tokens for `wacs.exe` there, not in **Extra arguments**, which anyone who can view settings can read and which the audit log records. Secret argument values are also hidden in a certificate request's output. A value typed straight into the `ConfigSetting` table as plain text is encrypted the first time it's used. The encryption keys, which also protect sign-in cookies and password reset tokens, are kept in the `Data` folder next to the database, protected with DPAPI for the machine. Back that folder up with the database: without the keys, stored secrets have to be entered again and everyone has to sign in again.

## Permissions

Pages are only available to users whose role has the matching feature, except the Administrator role, which has everything. The System Status and Processes pages need the `View System Status` feature, because the process list shows every process's command line. Roles and their permissions, users and API keys can only be changed by administrators.

Deleting a user, resetting their password or changing their roles signs them out within a minute, including pages they have open. After a change of roles they sign in again and get the new ones.

Some features stop short of what would hand over the server. `Edit Scheduled Tasks` covers running, ending, enabling, disabling and deleting tasks; adding or changing a task needs the Administrator role, because a task can run any program as SYSTEM. In the same way, `Start Restart Services` can't add, change, stop or delete services, and only administrators can change an app pool's identity.

## Audit log

The Audit Log page (Administration > Audit Log) shows who did what, when, from which IP address, and whether it worked. Only the Administrator role can open it. It records:

- Sign-ins: successful and failed attempts (with the user name that was typed), lockouts, single sign-on, sign-outs and sign-in rate limits (once a minute for each address that is over the limit).
- API keys that are missing, invalid, disabled or expired (the first 12 characters, the same prefix the API Keys page shows), and keys refused for lack of permission.
- Changes made in the panel's pages, and changes users make to their own password and two-factor settings. Secret setting values are never written to the log, only that they changed.
- API calls that can change something (anything but `GET`), with the key's name and the response status. Reads aren't recorded.

Entries are deleted after a year. The panel checks at startup and once a day. If an entry can't be written, the action still goes ahead and the error goes to the `IIGO` event log. Behind a reverse proxy the recorded address is the proxy's unless the proxy is trusted (see [Behind Cloudflare or another proxy](#behind-cloudflare-or-another-proxy)). Plugins can record their own entries through `AuditLogService`.

## API

Create a key on the API Keys page and send it in the `X-API-KEY` header. Each key is limited to the areas it's given, at one of these levels:

- `read` allows `GET` requests.
- `operate` also allows starting, stopping, restarting and recycling websites and app pools, requesting and cancelling certificates, running and stopping scheduled tasks, starting and restarting services, and checking for Windows updates. Apart from a certificate request, which installs the new certificate on the site's https bindings, it can't create, change or delete anything.
- `write` allows every request in the area, except adding and changing scheduled tasks (`POST /api/tasks` and `PUT /api/tasks/{name}`). Those need a full-access key, because a task can run any program as SYSTEM.

Services and Windows updates go up to `operate`; firewall, IP restrictions and monitors have no `operate` level. A request outside the key's permissions gets 403 with a `detail` naming the access it needs, such as `websites:write`. Administrators can change a key's permissions at any time on the API Keys page. A full-access key can call everything, including endpoints added later or by plugins, so treat it like an administrator password. Keys created before permissions existed have full access. Each address can make 60 calls a minute. Errors come back as JSON problem details with a `detail` or `errors` message. Times are UTC, and enums are names such as `Started` or `Inbound`.

| Area | Permission | Endpoints |
| --- | --- | --- |
| Websites | `websites` | `GET /api/websites`, `GET /api/websites/{id}`, `POST /api/websites`, `DELETE /api/websites/{id}`, `POST /api/websites/{id}/start` · `stop` · `restart`, `PUT /api/websites/{id}/path` |
| Bindings | `websites` | `POST` · `PUT /api/websites/{id}/bindings`, `DELETE /api/websites/{id}/bindings?protocol=&bindingInformation=`, `GET /api/websites/certificates` |
| Applications | `websites` | `POST /api/websites/{id}/applications`, `PUT` · `DELETE /api/websites/{id}/applications?path=/alias` |
| Certificate requests | `websites` | `GET` · `POST /api/websites/{id}/certificate`, `GET /api/certificates/requests`, `GET` · `DELETE /api/certificates/requests/{requestId}?since=` |
| App pools | `apppools` | `GET /api/apppools`, `GET /api/apppools/{name}`, `GET /api/apppools/{name}/applications`, `POST /api/apppools`, `DELETE /api/apppools/{name}`, `POST /api/apppools/{name}/start` · `stop` · `recycle` |
| Firewall | `firewall` | `GET /api/firewall/rules?search=`, `POST /api/firewall/rules`, `PUT` · `DELETE /api/firewall/rules?name=&direction=` |
| Scheduled tasks | `tasks` | `GET /api/tasks?search=`, `GET /api/tasks/{name}`, `POST /api/tasks`, `PUT` · `DELETE /api/tasks/{name}`, `POST /api/tasks/{name}/run` · `stop` · `enable` · `disable` |
| Windows updates | `updates` | `GET /api/updates`, `POST /api/updates/check` (starts a search; installing is only on the Check Updates page) |
| Services | `services` | `GET /api/services?search=`, `GET /api/services/{name}`, `POST /api/services/{name}/start` · `restart` (stopping, adding, changing and deleting are only on the Services page) |
| App Pool monitor | `monitors` | `GET /api/monitors/apppool`, `GET /api/monitors/apppool/events?days=30`, `GET` · `PUT /api/monitors/apppool/settings` |
| HTTPS monitor | `monitors` | `GET /api/monitors/https`, `GET /api/monitors/https/events?days=30`, `GET` · `PUT /api/monitors/https/settings` |
| IP restrictions | `ipsecurity` | `GET` · `POST` · `DELETE /api/IPSecurityRules` |

Notes:

- `POST /api/websites` creates a site with one http binding. Add https bindings afterwards; they need `certificateThumbprint` (the store is found if you leave `certificateStore` out).
- Certificate requests run simple-acme with the Certificates settings, like the Issue Certificate page, and need `websites:operate` to start or cancel. `GET /api/websites/{id}/certificate` lists the host names that can go on a certificate and shows `problem` when requests aren't set up. `POST` takes optional `hosts`, `commonName` and `verbose`; with no `hosts` it uses every eligible host name. It returns 202 with an `id` and `statusUrl` before the certificate is issued. Poll `GET /api/certificates/requests/{id}` until `state` is `Succeeded`, `Failed` or `Cancelled`. Pass the last response's `output.totalLines` as `since` to get only new output lines. After `Succeeded`, `certificates` lists the https bindings for those host names with each certificate's thumbprint and expiry. One request runs at a time, so starting another while one runs gets 409. Requests are kept in memory: the last 20 are listed, and a restart forgets them. A request still running after 20 minutes is stopped.
- Firewall rules have no ID. A rule is picked by `name`, plus `direction` when several rules share a name. A name that still matches more than one rule returns 409.
- Scheduled tasks are the ones in Task Scheduler's root folder, picked by name. `POST` and `PUT` need a full-access key; `tasks:write` covers enabling, disabling and deleting. `PUT` replaces the whole task, so send back what `GET` returned with your changes; a new `name` renames it. Tasks that run as a user with a stored password need `password` on every save. Trigger `start` and `expires` are the server's local time, since schedules follow its clock; a time sent with `Z` or an offset is converted. Tasks with `"editable": false` can only be run, stopped, enabled, disabled or deleted.
- `PUT .../settings` changes only the settings you send, as `{"settings": {"Name": "value"}, "notificationServices": ["Email"]}`. Leave out `notificationServices` to keep them. `GET .../settings` lists the setting names and the notification services you can use.
- `GET /api/IISApi/sites` still works for existing callers. It returns the same list as `GET /api/websites` and needs `websites` read access.

## Plugins

A plugin is a Razor class library that references `IIGO.Core` (not `IIGO`) and targets `net10.0`. A plugin built that way runs on the Windows and Linux editions. Implement `IIGO.Plugins.IIgoPlugin`, then put the build in `Plugins\<Name>\<Name>.dll` with its static files in `Plugins\<Name>\wwwroot`. A plugin that adds a sign-in provider registers an `IIGO.Authentication.IExternalLoginHandler`. A plugin that keeps its own files puts them in `PluginContext.DataDirectory`, which updates leave alone.

Plugins built against `IIGO` before `IIGO.Core` existed still load on Windows. `IIGO` forwards the types that moved.

Shared code changes go in `IIGO.Core`, which must not use Windows-only APIs. Add migrations there with `dotnet ef migrations add <Name> --project IIGO.Core --startup-project IIGO`.
