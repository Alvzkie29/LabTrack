# LabTrack Setup Guide

`LabTrackSetup.exe` installs LabTrack on Windows 10/11 (64-bit). The one file contains the Server, the dashboard, the Master PC service, and the PC Agent for student PCs. No .NET installation is needed.

| Computer | What to install | Installed by |
|---|---|---|
| Server PC | Server role: API, database, dashboard | `LabTrackSetup.exe` |
| Master PC of each laboratory | Master PC role: offline attendance for that laboratory | `LabTrackSetup.exe` |
| Student PCs | Student PC role: the PC Agent lock screen | `LabTrackSetup.exe` |

Do the sections in order. Each computer needs the one before it.

## 1. Before you start

- **Administrator rights** on every computer.
- **SQL Server Express** on the Server PC. If it is missing, keep Microsoft's `SQLEXPR_x64_ENU.exe` next to `LabTrackSetup.exe` (the build puts it in `dist`). Setup finds it, unpacks it, and installs SQL Server Express by itself; tick **I accept the Microsoft SQL Server license terms**. Installing SQL takes 10 to 20 minutes.
- **Same network** for all computers, set to **Private** in Windows: Settings > Network & internet > the network > Private. Setup's firewall rule does not apply on a Public network.
- **Free ports.** Close any other running copy of LabTrack: the API in Visual Studio or a `LabTrack.API.exe` window (port 7173), and any `LabSyncService.exe` window (port 5080).
- **USB drive** with `LabTrackSetup.exe`.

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
   - **Restore a database from a backup file (.bak).** Select **Choose backup file…** and pick a backup made on another LabTrack Server (for example a teammate's demo data). Setup restores it under the database name above, which must not exist yet. Its accounts, classes, and attendance come with it. No command line is needed.
   - **Fill the database with demo data** (optional checkbox, for demos and testing). On its first start the Server adds laboratories CL1–CL5 with 40 PCs each, sample faculty and student accounts (for example `CUST-0001` / `Custodian@123`), classes with a weekday timetable, and past attendance. It is added once; later restarts don't add it again. Not available together with restoring a backup, which brings its own data.
7. **Administrator password:** at least 12 characters with a lowercase letter and a digit. It is used for a new database. A reused or restored database keeps the password `admin@labtrack.local` already had there.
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
7. Select **Export student PC file** and save `LabTrack-CL1.labtrackpc` (named after the laboratory) to the USB drive. It lists the laboratory's workstations, so add every student PC on the dashboard's Laboratories page first. It holds the two addresses and public certificates only, no passwords or keys.

## 4. Files that end up on the USB drive

| File | From | Goes to |
|---|---|---|
| `LabTrackSetup.exe` | The build | Server PC and every Master PC |
| `SQLEXPR_x64_ENU.exe` | Next to the build in `dist` | Server PC without SQL Server (same folder as `LabTrackSetup.exe`) |
| `LabTrack-Server.labtrackpair` | Export pairing file on the Server | Every Master PC |
| `LabTrackSetup.exe` | The build | Also every student PC |
| `LabTrack-CL1.labtrackpc` | Export student PC file on a Master PC | That laboratory's student PCs |
| `LabTrack-Server.cer` | Export public certificate on the Server | Any other PC that opens the dashboard |

## 5. Student PCs

The Server and the laboratory's Master PC must be running.

1. Run `LabTrackSetup.exe` and choose **Student PC**.
2. **Install folder:** choose a folder outside Deep Freeze, such as `D:\LabTrack`. Setup adds an `Agent` subfolder. Students can read it but not change it.
3. Select **Choose student PC file…** and pick the laboratory's `.labtrackpc` file.
4. **This PC's name:** pick it from the list. Setup preselects it when the Windows computer name matches a workstation.
5. **Emergency code (optional):** a code of at least 6 characters that staff can type to unlock the PC when the Server and the Master PC are both down. No attendance is recorded with it.
6. Keep **Lock this PC until a student signs in** ticked. Untick it only for testing.
7. Select **Install**. Setup trusts the Server and Master PC certificates, checks that both answer from this PC, and sets the PC Agent to start at every Windows sign-in.
8. Sign out and sign in again. The LabTrack lock screen appears.

Anyone who signs in to Windows on this PC gets the lock screen, administrators included. Staff can unlock it for maintenance with their own LabTrack account, which the Server records in the audit log.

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

**Email reminders (optional):** The Server sends each faculty member a weekly email about missed lab hours. Setup can configure this, or you can skip it and the Server runs normally without emails.

1. In the Gmail account the reminders come from, turn on 2-Step Verification, then make an app password under **Google Account → Security → App passwords**.
2. In Setup (role **Server**), tick **Set up weekly email reminders**, enter the Gmail address and app password, and choose the day and time (Philippine time). **Count missed classes from** is optional: meetings before that date are not counted as missed.
3. Select **Send test email** to check the address and password. The test goes to the sender's own inbox.
4. On a new Server, the settings are saved with **Install**. On an installed Server, select **Save email settings**: the Server restarts, and if it does not come back the old settings are restored. To stop the emails, untick the box and select **Save email settings**.
5. On the dashboard, open **Email Reminders** and turn on automatic weekly emails. Setup never turns this on by itself.

## 7. When an address changes

Open Setup on the PC whose address changed. It shows a message when the installed address no longer belongs to that PC.

1. **On the Server:** type the new address or the computer name and select **Change address**. The database, keys, port, and data are kept.
2. Select **Export pairing file** again. If Setup says the certificate changed, select **Export public certificate** again as well.
3. **On each Master PC:** open Setup, choose the new pairing file, enter its password, and select **Pair again with this file**. The laboratory and queued attendance are kept.
4. **On each Master PC:** select **Export student PC file** again.
5. **On the student PCs:** open Setup, choose **Student PC**, pick the new file, and select **Install update**. The PC name and emergency code are kept.

When a Master PC's own address changes, use **Change address** on that Master PC, then do steps 4 and 5 for its laboratory.

Changing from an IP address to the computer name keeps the same certificate, so it only has to be done once.

## 8. Demo data and restoring a database

### Adding demo data to an installed Server

Run `LabTrackSetup.exe`, choose **Server**, and under **Database** select **Add demo data…**. LabTrack restarts once (up to a few minutes) and adds the same demo data as the install checkbox. Existing records are kept, and demo records that already exist are not added twice.

### Restoring a database from a backup file

To replace an installed Server's data with a backup (`.bak`), for example demo data from a teammate:

1. Run `LabTrackSetup.exe` and choose **Server**.
2. Under **Database**, select **Restore database from a backup file…** and choose the `.bak` file.
3. Confirm. Everything in LabTrack is replaced by the backup. LabTrack is offline for about a minute.

Before restoring, Setup saves a safety copy of the current database in SQL Server's backup folder and shows where. If the file is not a LabTrack backup, or LabTrack does not start on the restored data, Setup puts the safety copy back automatically. A backup made on a newer SQL Server version than the one on this PC cannot be restored; install the same or a newer SQL Server Express.

To make a backup to send to someone: in SQL Server Management Studio, right-click the database → **Tasks** → **Back Up…**, or run `sqlcmd -S .\SQLEXPRESS -E -Q "BACKUP DATABASE LabTrackDb TO DISK='C:\Users\Public\LabTrackDb.bak' WITH COPY_ONLY, INIT"`.

## 9. Updating

Back up the SQL database first. Then run the newer `LabTrackSetup.exe` on the same PC, choose the same role, and select **Install update**. The database, certificate, settings, attachments, and queued attendance are kept. If the new version does not start, Setup puts the previous version back and says whether it is responding.

On a student PC, **Install update** also applies a newly chosen student PC file, PC name, or emergency code; leave the emergency code empty to keep the current one. A PC Agent that is already running keeps its old version until its user signs out, so nobody's session is unlocked by the update.

## 10. If something goes wrong

| What you see | Likely cause | What to do |
|---|---|---|
| "A database named … already exists" | **Create a new database** is selected but the name is taken | Type another name, or select **Reuse an existing LabTrack database** |
| Sign-in fails right after installing | An existing database was reused or restored, so the admin keeps its old password | Sign in with that database's existing administrator password |
| "This backup was made on a newer SQL Server version" | The `.bak` came from a newer SQL Server than this PC's | Install the same or a newer SQL Server Express, then restore again |
| "…not a LabTrack database" | The `.bak` holds some other database | Choose a backup of a LabTrack database. Nothing was changed |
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
| Student PC: "could not reach the Server" or "the Master PC" | That PC is off, or this PC cannot find it by name | Check it is running and test with `ping` from the student PC. If the name only answers sometimes, use IP addresses (section 1) |
| Student PC: "does not accept the certificate" | The Server or Master PC certificate changed after the file was exported | Select **Export student PC file** again on the Master PC and use the new file |
| Student PC: "is not a workstation of laboratory …" | The PC is missing from the laboratory on the dashboard, or the file is older than the change | Add it on the Laboratories page, export the student PC file again, and pick the name from the list |
| Student PC lock screen says it can't reach the server | The Server is down; the PC Agent then tries the Master PC | Students can still log in through the Master PC. If both are down, staff can use the emergency code |
| "A service named … already exists" | A LabTrack service was installed by hand earlier | Stop and remove that service, then run Setup again |

## 11. Removing LabTrack

1. Run `LabTrackSetup.exe` on the PC and choose the role that is installed there.
2. Select **Uninstall…**.
3. Decide whether to tick the data checkbox:
   - **Server:** "Also delete uploaded attachments and report templates".
   - **Master PC:** "Also delete the offline snapshot and queued attendance". Setup shows how many attendance records have not been sent to the Server yet. Start the Server and wait for them to sync before deleting them.
4. Select **Uninstall**.

On a student PC there is no data checkbox: Setup closes the PC Agent, removes its files and its start at sign-in, and stops trusting the LabTrack certificates (unless this PC is also the Server or Master PC).

Setup removes the Windows service, program files, settings, certificate trust, and firewall rule. Left unticked, the data folder stays, and a later install to the same folder uses it again.

Setup never deletes the SQL database. To remove its records as well, drop the database in SQL Server yourself.

After a Server is uninstalled and installed again, it has a new certificate and pairing key: export a new pairing file and use **Pair again with this file** on each Master PC.
