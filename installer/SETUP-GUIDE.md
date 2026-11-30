# LabTrack Setup Guide

`LabTrackSetup.exe` installs LabTrack on Windows 10/11 (64-bit). The one file contains the Server, the dashboard, and the Master PC service. No .NET installation is needed.

| Computer | What to install | Installed by |
|---|---|---|
| Server PC | Server role: API, database, dashboard | `LabTrackSetup.exe` |
| Master PC of each laboratory | Master PC role: offline attendance for that laboratory | `LabTrackSetup.exe` |
| Student PCs | PC Agent | By hand (see section 5) |

Do the sections in order. Each computer needs the one before it.

## 1. Before you start

- **Administrator rights** on every computer.
- **SQL Server Express** on the Server PC. If it is missing, download Microsoft's SQL Server Express media, extract it, and point Setup at its `setup.exe`.
- **Same network** for all computers, set to **Private** in Windows: Settings > Network & internet > the network > Private. Setup's firewall rule does not apply on a Public network.
- **Free ports.** Close any other running copy of LabTrack: the API in Visual Studio or a `LabTrack.API.exe` window (port 7173), and any `LabSyncService.exe` window (port 5080).
- **USB drive** with `LabTrackSetup.exe`. For the student PCs also bring `LabTrackAgent.exe` and `agent.config.json`.

### Choose how the computers find each other

From the Master PC, open a command prompt and run `ping SERVER-COMPUTER-NAME`, using the Server PC's computer name.

- **It replies:** use the computer name as the address in Setup. The name stays valid when the IP address changes.
- **It does not reply:** use the IP address in Setup. When the IP changes, follow section 7.

## 2. Install the Server

1. Run `LabTrackSetup.exe`. If Windows SmartScreen appears, choose **More info**, then **Run anyway**, and accept the administrator prompt.
2. Role: **Server**.
3. **Install folder:** keep `C:\Program Files\LabTrack` or choose another folder on a local drive. Setup adds a `Server` subfolder.
4. **Address:** the computer name (suggested), or the PC's IP address. **Port:** 7173.
5. **SQL Server instance:** usually `SQLEXPRESS`.
6. **Database name:** letters, digits, and underscores only. Then choose one:
   - **Create a new, empty database with this name** (default). Setup creates it. If the name is already taken, Setup stops and asks for another name.
   - **Reuse an existing LabTrack database.** Its records and accounts are kept.
7. **Administrator password:** at least 12 characters with a lowercase letter and a digit. It is used for a new database. A reused database keeps the password `admin@labtrack.local` already had there.
8. Leave both checkboxes ticked and select **Install**. Wait for "Installed and responding at https://…:7173".
9. Select **Open LabTrack** and sign in as `admin@labtrack.local`.
10. Set up the data: laboratories and their PCs, users, the academic year, the schedule, and the student lists.
11. In Setup, select **Export pairing file** and give it a password of at least 12 characters. Save it to the USB drive. Tell the Master PC operator the password separately.
12. Select **Export public certificate** and save `LabTrack-Server.cer` to the USB drive.

## 3. Install each Master PC

The Server must be running, and its laboratory must exist on the dashboard.

1. Run `LabTrackSetup.exe` and choose **Master PC**.
2. **Install folder:** choose a folder outside Deep Freeze, such as `D:\LabTrack`. Setup adds a `Master` subfolder.
3. **Address:** this PC's computer name, or its IP address. **Port:** 5080.
4. Select **Choose pairing file…**, enter its password, and select **Connect and load laboratories**.
5. Choose this PC's laboratory and select **Install**. Setup waits until the first snapshot arrives from the Server, which can take up to 90 seconds.
6. Open `https://localhost:5080/`. The Master PC's status page should say it is connected and show the laboratory, the time of the last update, and the number of students in the offline list.
7. Select **Export public certificate** and save `LabTrack-Master.cer` to the USB drive.

## 4. Files that end up on the USB drive

| File | From | Goes to |
|---|---|---|
| `LabTrackSetup.exe` | The build | Server PC and every Master PC |
| `LabTrack-Server.labtrackpair` | Export pairing file on the Server | Every Master PC |
| `LabTrack-Server.cer` | Export public certificate on the Server | Student PCs and any PC that opens the dashboard |
| `LabTrack-Master.cer` | Export public certificate on a Master PC | That laboratory's student PCs |
| `LabTrackAgent.exe`, `agent.config.json` | The PC Agent build | Student PCs |

## 5. Student PCs

Setup does not install the PC Agent yet.

1. Trust the certificates: double-click `LabTrack-Server.cer`, select **Install Certificate**, **Local Machine**, **Place all certificates in the following store**, **Trusted Root Certification Authorities**. Do the same for `LabTrack-Master.cer`.
2. Copy `LabTrackAgent.exe` and `agent.config.json` to `C:\LabTrack\agent`.
3. Edit `agent.config.json` with the same addresses chosen in Setup:
   - `ApiBaseUrl`: `https://SERVER:7173/api`
   - `MasterPcUrl`: `https://MASTER:5080`
   - `PcIdentifier`: the PC's code on the Laboratories page, such as `CL1-PC01`
4. In a browser on the student PC, open `https://SERVER:7173/api/agent/health` and `https://MASTER:5080/health`. Both should load with a padlock and no warning.
5. Start `LabTrackAgent.exe`.

## 6. Starting and stopping

Both roles are Windows services and start with Windows. In an administrator command prompt:

| Action | Command |
|---|---|
| Stop the Server | `sc stop LabTrackServer` |
| Start the Server | `sc start LabTrackServer` |
| Stop the Master PC service | `sc stop LabTrackMaster` |
| Start the Master PC service | `sc start LabTrackMaster` |

**The Master PC's own pages** (replace `MASTER` with the Master PC's address):

| Address | What it shows |
|---|---|
| `https://MASTER:5080/` | Status page: whether the main server is reachable, the last update, and what is waiting to be sent. There is no dashboard on a Master PC |
| `https://MASTER:5080/confirm` | Offline faculty confirmation. While the Server is reachable it sends you to Confirm Sessions on the dashboard |
| `https://MASTER:5080/health` | The same status as raw data, used by the PC Agents |

**Dashboard outage page**

After installing a dashboard build with the outage page, open the Server's trusted HTTPS address once while it is online on each browser you use. That browser can then show the LabTrack outage page when you open or reload the same address during an outage. Use **Try again** to reopen the dashboard.

Select **Open Master PC status** and enter your laboratory's Master PC address the first time. The browser saves that address for future outages. Use **Change Master PC address** if the PC moves or you switch laboratories.

**Confirming a class while the Server is down:**

1. On the Master PC's status page, select **Confirm class sessions offline**, or open `https://MASTER:5080/confirm`.
2. A lab assistant or custodian signs in with their usual LabTrack School ID or email and password.
3. The page lists today's classes in that laboratory. The assigned faculty member enters their PIN.
4. The page shows "Confirmed offline — will be sent when the server is back".
5. When the Server returns, the Master PC sends the confirmation within about 30 seconds. It appears in **Confirm Sessions** marked "(offline, Master PC …)", and a lab assistant gives the final confirmation there.

The Master PC must have synced with the Server before the outage, and the faculty member needs a PIN set and must be the one assigned to the class.

**Email reminders:** Setup does not write the email settings. Add the `Email` section (host, port, user name, app password, `SendDay`, `SendHour`, `CountMissedFrom`) to `appsettings.Production.json` in the Server's install folder, then stop and start the Server.

## 7. When an address changes

Open Setup on the PC whose address changed. It shows a message when the installed address no longer belongs to that PC.

1. **On the Server:** type the new address or the computer name and select **Change address**. The database, keys, port, and data are kept.
2. Select **Export pairing file** again. If Setup says the certificate changed, select **Export public certificate** again as well.
3. **On each Master PC:** open Setup, choose the new pairing file, enter its password, and select **Pair again with this file**. The laboratory and queued attendance are kept.
4. **On the student PCs:** update the address in `agent.config.json`, and install the new certificate if it changed.

When a Master PC's own address changes, use **Change address** on that Master PC, then update `MasterPcUrl` on its student PCs.

Changing from an IP address to the computer name keeps the same certificate, so it only has to be done once.

## 8. Updating

Back up the SQL database first. Then run the newer `LabTrackSetup.exe` on the same PC, choose the same role, and select **Install update**. The database, certificate, settings, attachments, and queued attendance are kept. If the new version does not start, Setup puts the previous version back and says whether it is responding.

## 9. If something goes wrong

| What you see | Likely cause | What to do |
|---|---|---|
| "A database named … already exists" | **Create a new database** is selected but the name is taken | Type another name, or select **Reuse an existing LabTrack database** |
| Sign-in fails right after installing | An existing database was reused, so the admin keeps its old password | Sign in with that database's existing administrator password |
| "Port … is already in use" | Another program, or another copy of LabTrack, is using the port | Stop it, or choose another port |
| Install fails with "Windows reported: …" | The service could not start; the text gives the reason (often SQL Server) | Fix the setting named in the message and select **Install** again. Setup has already cleaned up, and the database and data are kept |
| "An earlier installation on this PC did not finish" | A previous attempt was interrupted | Check the settings and select **Install** |
| Master PC: "has not received a snapshot from the Server" | The Server is stopped or unreachable, or the laboratory is inactive | Start the Server, check both PCs are on a Private network, test with `ping`, then install again |
| "The pairing password is incorrect or the file is damaged" | Wrong password or an old pairing file | Export a new pairing file on the Server |
| Master PC page says "Not reachable" while the Server runs | The Server was updated or its address changed | On the Master PC, check the Server address with `ping`; after an address change follow section 7 |
| Offline confirmation says "no current offline confirmation data" | The Master PC last synced with a Server that did not have the feature | Update the Server first, then the Master PC, and wait for one update from the Server |
| "This PC no longer has the installed address" | The IP address changed | Follow section 7 |
| Certificate warning in a browser | The PC does not trust the certificate, or a different address was typed | Install the exported `.cer` as a trusted root, and use the address chosen in Setup |
| Another PC cannot open the dashboard | Firewall or network | Set the network to Private, check the address with `ping`, and turn off device isolation on a hotspot |
| "A service named … already exists" | A LabTrack service was installed by hand earlier | Stop and remove that service, then run Setup again |

## 10. Removing LabTrack

1. Run `LabTrackSetup.exe` on the PC and choose the role that is installed there.
2. Select **Uninstall…**.
3. Decide whether to tick the data checkbox:
   - **Server:** "Also delete uploaded attachments and report templates".
   - **Master PC:** "Also delete the offline snapshot and queued attendance". Setup shows how many attendance records have not been sent to the Server yet. Start the Server and wait for them to sync before deleting them.
4. Select **Uninstall**.

Setup removes the Windows service, program files, settings, certificate trust, and firewall rule. Left unticked, the data folder stays, and a later install to the same folder uses it again.

Setup never deletes the SQL database. To remove its records as well, drop the database in SQL Server yourself.

After a Server is uninstalled and installed again, it has a new certificate and pairing key: export a new pairing file and use **Pair again with this file** on each Master PC.
