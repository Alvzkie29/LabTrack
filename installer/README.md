# LabTrack Windows Setup

`dist/LabTrackSetup.exe` installs the Server, Master PC, or Student PC role on a Windows x64 computer. The executable includes the LabTrack applications, dashboard, PC Agent, and .NET runtimes. Windows administrator access is required.

For step-by-step instructions to hand to the people installing LabTrack, see [SETUP-GUIDE.md](SETUP-GUIDE.md). The build copies it to `dist/README.md` beside the installer.

Setup installs each role into its own subfolder of the **Install folder**, which defaults to `C:\Program Files\LabTrack`. Choose another folder on a local drive, such as `D:\LabTrack`, when the role must live outside the system drive. Setup remembers the folder for updates, and a new folder that Setup creates is writable only by administrators.

## Server

1. Choose **Server**. Setup suggests the computer name as the address and detects installed local SQL Server instances. Confirm the address if the PC has multiple network adapters. A DNS hostname or DHCP reservation avoids having to re-pair PCs when the IP changes.
2. Enter the database name and choose **Create a new, empty database with this name** or **Reuse an existing LabTrack database**. Setup refuses to create a database whose name is taken and refuses to reuse one that does not exist, so an existing database is never picked up by accident. A database created by an attempt that then fails is dropped again; an existing database is never dropped. The Windows account running setup needs permission to create the database and grant the service access on the chosen SQL instance.
3. Enter an initial administrator password. In a reused database an existing `admin@labtrack.local` account keeps its password. If SQL Server Express is absent, choose the signed `setup.exe` from Microsoft’s extracted Express media and accept its license terms. Setup installs the database engine with Windows authentication. [Microsoft SQL Server command-line installation](https://learn.microsoft.com/en-us/sql/database-engine/install-windows/install-sql-server-from-the-command-prompt)
4. Select **Install**. Setup installs the service, generates its HTTPS certificate, and checks the dashboard. **Allow access from the local subnet** creates an inbound rule for the selected HTTPS port on Windows Private and Domain profiles.
5. Open the dashboard and create or confirm the laboratory records. In Setup, select **Export pairing file** and protect it with a password. Transfer the pairing file to the Master PC and share its password separately.

## Master PC

1. Run the same setup and choose **Master PC**.
2. Choose the pairing file and enter its password. Select **Connect and load laboratories**, then pick the laboratory. The file carries the Server URL and certificate fingerprint, so manual server IP and sync-key entry are unnecessary.
3. Confirm the suggested LAN address and select **Install**. Setup starts Lab Sync Service and checks that it can receive its first snapshot. The default Master PC service port is 5080.

Setup can trust the generated HTTPS certificate on the computer where it runs. The Master PC checks the Server certificate using the fingerprint in the pairing file. Browsers and workstation agents on other devices still need to trust the relevant public certificates according to the institution’s device policy. Use **Export public certificate** to obtain the public `.cer` for distribution.

## Student PC

1. On the laboratory's Master PC, select **Export student PC file**. Setup reads the laboratory's room code and workstation names from the Server with the Master PC's sync key, and writes a `.labtrackpc` file with the Server and Master PC URLs, their public certificates, and the workstation names. The file holds no secrets.
2. On each student PC, run Setup and choose **Student PC**. Choose the file, pick the PC's workstation name, and optionally set a staff emergency code (stored as a salted PBKDF2 hash in the format the PC Agent checks).
3. Select **Install**. Setup adds the two certificates to the computer's trusted roots after checking that each is a non-CA certificate for its URL, then checks `api/agent/health` on the Server and `/health` on the Master PC with Windows' normal certificate validation. It installs the PC Agent into a `release-*` folder with its `agent.config.json`, and starts it at every sign-in through `HKLM\...\CurrentVersion\Run`.

The Agent folder is readable by users and writable only by administrators and SYSTEM. **Install update** switches the sign-in entry to a new release but leaves a running PC Agent alone, so a student's session is never unlocked by an update; old releases are deleted once nothing uses them. **Uninstall** closes running PC Agents, turns the lock screen's Task Manager, Lock, and Change password policies back on for signed-in users, and removes the certificates unless a Server or Master PC on the same computer uses them.

The build publishes the PC Agent from `../LabTrackPCAgent/LabTrackAgent.csproj`; pass `-AgentProject` to use another checkout.

## If an installation fails

Setup records a role as installed only after its Windows service has answered a health check: the dashboard for the Server, and a first snapshot received from the Server for the Master PC. When a first install fails, Setup removes the service, release files, generated settings, certificate trust, and firewall rule it created, and shows the reason Windows logged. The settings stay on screen; correct them and select **Install** again, or close Setup and reopen it later. The SQL database, Server attachments (`App_Data`), and the Master PC queue (`data`) are kept. An existing `admin@labtrack.local` account keeps the password it was first created with.

## When a PC's address changes

Setup suggests the computer name as the address. The name stays valid when DHCP gives the PC a new IP address, so nothing has to be changed as long as the other PCs can reach it by name. The certificate always covers the computer name and `localhost` in addition to the address chosen.

If a role was installed with an IP address that has since changed, Setup says so when it opens on that PC. Enter the new address or the computer name and select **Change address**. Setup keeps the database, keys, port, and data, issues a new certificate only when the existing one does not cover the new address, restarts the service, and restores the earlier settings if the service does not respond.

After changing the Server's address, export a new pairing file. On each Master PC, open Setup, choose that file, enter its password, and select **Pair again with this file**; Setup keeps the laboratory and the queue and checks that a new snapshot arrives. When the certificate changed, export the public certificate again for the other PCs. After changing a Master PC's address, update the Master PC address on that laboratory's student PCs.

## Uninstalling

Open Setup on the PC, choose the installed role, and select **Uninstall…**. Setup removes that role's service, release files, settings, certificate trust, and firewall rule. The data folder (`App_Data` or `data`) is deleted only when the checkbox is ticked; otherwise it is kept and the install folder stays remembered for a later install. Setup never drops the SQL database or the service account's SQL login. A service that Setup did not install is left alone.

## Updates and existing manual installs

Run a newer setup for the same role and select **Install update**. Installer-managed updates keep the database, HTTPS certificate, service settings, Server attachment storage, and Master PC queue. The previous application release is kept locally. If the new service fails its health check, Setup points the service back at the previous release, starts it, and reports whether it is responding again. A Server update applies its database changes when the new release starts, so back up the database before updating.

For a service installed manually, schedule a maintenance window and stop the manual service before installing on the same port. Setup can reuse the database you select. Copying data or settings from a separately installed Master PC is a separate migration because its encrypted cache depends on its Windows service identity.

Setup turns on offline faculty confirmation: a new Server gets `Sync:OfflineConfirmation:Enabled`, a new Master PC gets `Sync:EnableOfflineConfirmation`, and an update adds the setting to an installation that does not have it yet. A value already in the settings file, including `false`, is left alone. With it on, the Server sends each Master PC the password hashes of active lab assistants and custodians and the PIN hashes of the faculty assigned to that laboratory's classes; see `docs/offline-faculty-confirmation.md`.

## Building and releasing the installer

### One-time setup on the development PC

1. Install Node.js and the .NET 10 SDK. Visual Studio with .NET 10 already includes the SDK.
2. Open PowerShell in the repository root.
3. Install the dashboard's dependencies:

```powershell
npm --prefix labtrack_frontend ci
```

### Every time the code changes

1. Get the latest code with `git pull`.
2. If the pull changed `labtrack_frontend/package-lock.json`, run the `npm --prefix labtrack_frontend ci` command again.
3. Close LabTrack Setup if it is open, and keep about 2 GB free on the repository's drive.
4. Build the installer, which takes a few minutes:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File installer/Build-Installer.ps1
```

5. The build ends by printing the installer's SHA-256 checksum. `dist/LabTrackSetup.exe` and `dist/README.md` (a copy of [SETUP-GUIDE.md](SETUP-GUIDE.md)) are the two files to hand out. If Setup was open from `dist`, the build saves `dist/LabTrackSetup-new.exe` instead and prints a warning.

The build publishes both self-contained `win-x64` applications, builds the dashboard into the Server's `wwwroot`, leaves out every `appsettings*.json`, and embeds the result in the installer. It stages about 1 GB under `obj/` in the repository and deletes it afterwards. An optional `-PackageSource` points to a local NuGet package cache for offline builds. Release signing is separate and requires the organization's code-signing certificate.

Build the installer only with this script. Running `installer/LabTrackSetup.csproj` from Visual Studio starts Setup without the applications packed inside, and installing then fails with "This installer was built without a LabTrack payload."

### Putting a build on a PC

1. Copy `dist/LabTrackSetup.exe` and `dist/README.md` to the PC.
2. On a Server with real data, back up the SQL database first.
3. Run `LabTrackSetup.exe` and choose the role for that PC.
4. Select **Install** on a PC without LabTrack, following `README.md`, or **Install update** on a PC that already has it. An update keeps the database, settings, and data.
5. Wait for "Installed and responding", then open the dashboard and check the change.
6. Update the Server first, then each Master PC.

On a development PC, stop the API in Visual Studio before installing, because both use port 7173, and choose **Create a new, empty database** with its own name so the development database is left alone. While the installed service runs, the API cannot start in Visual Studio on the same port; stop the service with `sc stop LabTrackServer` first.

### Sharing the installer

`dist/` is ignored by git, and GitHub rejects files over 100 MB, so the installer is never committed. Share it on a USB drive or as a file attached to a GitHub Release.

### If the build fails

| Message | Fix |
|---|---|
| "Frontend dependencies are missing" | Run `npm --prefix labtrack_frontend ci` |
| "Publishing … failed" | The code does not compile. Open the solution in Visual Studio, fix the errors, and build again |
| "Building the dashboard failed" | A frontend error. Run `npm --prefix labtrack_frontend run build` to see it |
| "Could not find file …" or disk errors | Free disk space, then build again |
