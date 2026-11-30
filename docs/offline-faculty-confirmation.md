# Offline faculty confirmation in CL1

When the central LabTrack server is unavailable, a lab assistant can open `https://MASTER_IP:5080/confirm` from the CL1 Master PC or a device on the lab network. The browser must trust the Master PC’s HTTPS certificate, and the address must match that certificate. While the server is reachable, the page redirects to Confirm Sessions on the dashboard.

The assistant signs in with their usual LabTrack School ID or email and password. The page lists that day’s CL1 classes and the number of student logins queued for each one. The assigned faculty member selects their name and enters their PIN. Five wrong attempts lock the PIN on that Master PC for five minutes. The Master PC saves a successful verification to disk and shows **Confirmed offline — will be sent when the server is back**.

When connectivity returns, Lab Sync Service sends attendance before faculty confirmations. The server checks the class date, laboratory, faculty assignment, credentials, and duplicate status. Accepted confirmations appear in **Confirm Sessions** as **Faculty confirmed (offline, Master PC CL1)** and are recorded in the **Audit Log**. The lab assistant gives final confirmation on the dashboard to credit the hours.

## Sequence diagram

```mermaid
sequenceDiagram
    actor Assistant as Lab assistant
    actor Faculty
    participant Master as CL1 Master PC
    participant Server as LabTrack server
    participant DB as LabTrack database

    Master->>Server: Refresh CL1 snapshot while online
    Server-->>Master: Schedule, offline account verifiers and existing confirmations
    Assistant->>Master: Open /confirm
    Master->>Server: Check readiness
    alt Server online
        Master-->>Assistant: Redirect to Confirm Sessions
    else Server unavailable
        Assistant->>Master: Sign in with LabTrack credentials
        Master-->>Assistant: Show today's classes and queued login counts
        Faculty->>Master: Select assigned name and enter PIN
        Master->>Master: Verify PIN and save queued confirmation
        Master-->>Assistant: Show offline confirmation receipt
    end
    Note over Master,Server: Connectivity returns
    Master->>Server: Upload queued attendance
    Server-->>Master: Acknowledge attendance
    Master->>Server: Upload queued faculty confirmations
    Server->>DB: Revalidate, save faculty confirmation and audit entry
    Assistant->>Server: Give final confirmation on the dashboard
    Server->>DB: Credit confirmed hours
```

## Limitations

- The Master PC needs a successful sync before an outage. The snapshot normally refreshes every 15 minutes and expires after 24 hours by default. It covers the snapshot day and the following day in Philippine time.
- Only allowlisted CL1 lab assistants and the faculty member assigned to a class can use the fallback. Account, PIN, assignment, or schedule changes after the last refresh may be missing from the page. The server checks current records on upload and may reject the queued confirmation.
- Staff password hashes and assigned faculty PIN hashes are cached under the Windows identity running Lab Sync Service. The cache, PIN attempt history, and confirmation queue use Windows DPAPI encryption. The Master PC and its storage must remain available throughout the outage.
- The offline page records faculty verification only. Final confirmation and crediting hours require the server and dashboard. A rejected upload stays in the encrypted Master PC store and its reason is written to the service log.

## Configuration

1. Deploy the API and dashboard together. The API applies the `AddOfflineSessionConfirmation` database migration on startup.
2. In the server’s production configuration, set `Sync:OfflineConfirmation:LabId` to the database ID for CL1, `Sync:OfflineConfirmation:ApiKey` to a new key dedicated to that Master PC, and `Sync:OfflineConfirmation:StaffSchoolIds` to the list of allowed lab assistant School IDs. The dedicated key is separate from `Sync:ApiKey`, which existing attendance-only installations use. In environment variables, these are `Sync__OfflineConfirmation__LabId`, `Sync__OfflineConfirmation__ApiKey`, and `Sync__OfflineConfirmation__StaffSchoolIds__0` for the first assistant, with increasing indexes for additional assistants.
3. Publish `LabSyncService` for the Master PC with `dotnet publish LabSyncService -c Release`. Keep its existing `appsettings.json`, HTTPS binding on port 5080, and `data` directory when updating the service. Set `Sync:LabId` and `Sync:ApiKey` to the CL1 ID and its dedicated key, set `Sync:ServerUrl` to the central HTTPS URL, and set `Sync:EnableOfflineConfirmation` to `true`. The Master PC must trust the server’s HTTPS certificate. Keep the same Windows service identity for future upgrades and restrict access to the service’s configuration and data directories to that identity and administrators.
4. On the lab network, verify that `/confirm` directs to the dashboard while the server is up. In a controlled outage, verify that a CL1 assistant can sign in, that the fifth wrong PIN locks the faculty account on the Master PC, and that the page can queue a valid confirmation. After restoring the server, verify the offline label, Audit Log entry, and the separate final confirmation.
