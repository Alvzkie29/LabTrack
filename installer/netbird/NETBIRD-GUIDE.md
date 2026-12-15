# Running LabTrack over NetBird (and switching back to the LAN)

NetBird gives each LabTrack computer a private address (`100.x.y.z`) that works on any network with internet.
Only computers you enroll can reach the Server and the Master PC. The school's own servers, routers and
firewalls are not changed.

## The easy way: one install with LabTrackSetup.exe

When `LabTrackSetup.exe` was built with NetBird inside it (see "Building Setup with NetBird" below), every
role shows the option **"Also connect this PC to the school's NetBird network"**:

1. Create a reusable setup key in the NetBird console (step 1 below).
2. On each computer, run Setup as usual, tick the NetBird option, and paste the key.
   Setup installs NetBird silently, joins the network, and on the Server and Master PC lets NetBird
   computers in through the firewall on the LabTrack port only. The key is not saved anywhere.
3. Nothing else changes. The PC Agent and the Master PC still use the LAN address first. When it doesn't
   answer, they look for the Server and Master PC at their NetBird addresses by themselves, and use
   whichever answers with the real LabTrack certificate.

Install student PCs while they are on the lab network: Setup checks that the Server and Master PC answer
at their LAN addresses before it installs the PC Agent.

### Building Setup with NetBird

1. Download NetBird's official MSI from <https://pkgs.netbird.io/windows/msi/x64> and save it in
   `installer/netbird/` (it is ignored by git).
2. Run `installer/Build-Installer.ps1` as usual. It checks the MSI's digital signature and bundles it.
   Without an MSI there, Setup is built without the NetBird option.

## The manual way: the switch script

`Switch-LabTrackNetwork.ps1` (in this folder) moves an already-installed computer to NetBird and back.
Going back to the LAN restores the exact settings LabTrack Setup wrote, so the LAN setup is always plan B.
With the automatic fallback above, this script is only needed for PCs installed by an older Setup.

Run every command below in **PowerShell as Administrator** (right-click PowerShell > Run as administrator).

## 1. Create the NetBird network (once, on any PC)

1. Sign up at <https://app.netbird.io> with the account that will own the lab network.
2. Open **Setup Keys** > **Create Setup Key**:
   - Name: `LabTrack simulation`
   - **Reusable**: on
   - Expires in: **1 day**
   - Auto-assigned groups: `labtrack`
3. Copy the key. Treat it like a password: anyone with it can join your network until it expires.
   Don't paste it into chats or documents.

## 2. Install NetBird on the Server and the Master PC first

On each of the two computers:

1. Download and install the Windows client from <https://netbird.io/download>.
2. Join the network:
   ```powershell
   netbird up --setup-key PASTE-THE-KEY-HERE
   ```
3. Check it, and note the **NetBird IP** it shows:
   ```powershell
   netbird status
   ```
   "Management: Connected" and "Signal: Connected" mean it worked.

In the NetBird console, **Peers** lists both computers with their NetBird IPs.
Rename them `labtrack-server` and `labtrack-master` so they are easy to find.

## 3. Switch the Server and the Master PC to NetBird

Copy this folder to each computer (a USB drive works), open PowerShell as Administrator in it, and run:

```powershell
Set-ExecutionPolicy -Scope Process Bypass
```

**On the Server** (this only adds a firewall rule for NetBird computers on the LabTrack port):
```powershell
.\Switch-LabTrackNetwork.ps1 -Mode NetBird
```

**On the Master PC** (use the Server's NetBird IP):
```powershell
.\Switch-LabTrackNetwork.ps1 -Mode NetBird -Server 100.x.y.z
```
Then open `https://localhost:5080/` on the Master PC. Its status page should say it is connected to the Server.

## 4. Test with ONE student PC before the others

1. Install NetBird and run `netbird up --setup-key ...` as in step 2.
2. Switch it, using the Server's and the Master PC's NetBird IPs:
   ```powershell
   .\Switch-LabTrackNetwork.ps1 -Mode NetBird -Server 100.x.y.z -Master 100.a.b.c
   ```
   The last lines should say both "answers."
3. Sign out of Windows and sign back in. The PC Agent should show "Connected to the LabTrack Server".
4. Sign in as a student and confirm attendance once.

Only if that works, repeat steps 1-3 on the remaining student PCs.

## 5. Dashboard from a staff laptop

Install NetBird on the laptop and join with the same key, then open `https://SERVER-NETBIRD-IP:7173`.
The browser warns that the certificate is for another name. That is expected for this test: the address is
the Server's NetBird IP, which is not in its certificate.

## Going back to the LAN (any time, on any computer)

```powershell
.\Switch-LabTrackNetwork.ps1 -Mode LAN
```
Student PCs: sign out and back in afterwards. NetBird can stay installed; to turn it off as well:
```powershell
netbird down
```

To see what a computer is using now:
```powershell
.\Switch-LabTrackNetwork.ps1 -Mode Status
```

## After the simulation

- In the NetBird console, delete the setup key (or let it expire after 1 day).
- To keep using NetBird, create a new key for each rollout instead of reusing this one.

## If something doesn't work

| What you see | What to do |
|---|---|
| `netbird status` does not say Connected | The network may block NetBird. Try a phone hotspot to confirm; if it works there, ask school IT. Use `-Mode LAN` meanwhile. |
| The script says the Server "does NOT answer yet" | Run `netbird status` on both PCs; both must be Connected. On the Server, run the script with `-Mode Status` and check the NetBird firewall rule is listed. |
| PC Agent still shows the old address | Sign out of Windows and back in: the agent reads its settings only when it starts. |
| Master PC status page says it can't reach the Server | Check the IP you gave with `-Server`; run the script again with the right one. |
