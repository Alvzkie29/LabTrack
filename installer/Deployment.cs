using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LabSyncService;
using Microsoft.Data.SqlClient;
using Microsoft.Win32;

namespace LabTrack.Setup;

// Agent is a student PC: the PC Agent, started at each sign-in. It has no service, port, or certificate of its own.
internal enum MachineRole { Server, Master, Agent }
internal record InstallRequest(MachineRole Role, string Url, string Instance, string Database, string Password,
    string? SqlMedia, bool AllowLan, bool TrustLocalCertificate, ServerPairing? Pairing, LabOption? Lab, string Folder, bool NewDatabase,
    EmailSettings? Email = null, string? RestoreFrom = null, bool DemoData = false);
// Verified is set only after the installed service has answered its health check.
internal record Installation(string Url, string Release, string CertificateSha256, bool Verified = false);
internal enum HealthCheck { FirstInstall, Update, Rollback }

internal static partial class Deployment
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private const string ConfigFile = "appsettings.Production.json";

    private const string RegistryPath = @"SOFTWARE\LabTrack";
    private static string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

    // Each role lives in its own subfolder of the folder chosen in Setup, which is remembered in the registry.
    private static string Root(MachineRole role)
    {
        using var key = Registry.LocalMachine.OpenSubKey(RegistryPath);
        return key?.GetValue(role + "Folder") as string ?? Path.Combine(ProgramFiles, "LabTrack", role.ToString());
    }

    /// <summary>The folder chosen for this role in Setup, without the role's own subfolder.</summary>
    public static string InstallFolder(MachineRole role) => Path.GetDirectoryName(Root(role))!;

    private static void UseFolder(MachineRole role, string folder)
    {
        const string invalid = @"Choose an install folder on a local drive of this PC, such as D:\LabTrack.";
        folder = folder.Trim();
        if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidOperationException(invalid);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var drive = Path.GetPathRoot(full)!;
        if (full.Length <= drive.Length || !Directory.Exists(drive) || new DriveInfo(drive).DriveType != DriveType.Fixed)
            throw new InvalidOperationException(invalid);

        if (!Directory.Exists(full))
        {
            // On a data drive new folders are writable by every user, so a folder Setup creates is locked down.
            var directory = Directory.CreateDirectory(full);
            if (!full.StartsWith(ProgramFiles + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                var acl = directory.GetAccessControl();
                acl.SetAccessRuleProtection(true, false);
                const InheritanceFlags children = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
                foreach (var (sid, rights) in new[]
                {
                    (WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl),
                    (WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl),
                    (WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute)
                })
                    acl.SetAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), rights, children, PropagationFlags.None, AccessControlType.Allow));
                directory.SetAccessControl(acl);
            }
        }
        using var key = Registry.LocalMachine.CreateSubKey(RegistryPath);
        key.SetValue(role + "Folder", Path.Combine(full, role.ToString()));
    }
    private static string ServiceName(MachineRole role) => role switch
    {
        MachineRole.Server => "LabTrackServer",
        MachineRole.Master => "LabTrackMaster",
        _ => "LabTrackAgent" // never created; the PC Agent starts at sign-in instead
    };
    private static string ExeName(MachineRole role) => role switch
    {
        MachineRole.Server => "LabTrack.API.exe",
        MachineRole.Master => "LabSyncService.exe",
        _ => "LabTrackAgent.exe"
    };
    private static SecurityIdentifier ServiceIdentity(MachineRole role) => new(
        role == MachineRole.Server ? WellKnownSidType.NetworkServiceSid : WellKnownSidType.LocalServiceSid, null);
    private static string IdentityName(MachineRole role) => ServiceIdentity(role).Translate(typeof(NTAccount)).Value;

    private static string InstallationPath(MachineRole role) => Path.Combine(Root(role), "installation.json");

    /// <summary>The installation that passed its health check, or null when this role still needs a first install.</summary>
    public static Installation? ReadInstallation(MachineRole role)
    {
        var path = InstallationPath(role);
        if (!File.Exists(path)) return null;
        Installation? saved;
        try { saved = JsonSerializer.Deserialize<Installation>(File.ReadAllText(path)); }
        catch (JsonException) { return null; }
        if (saved is null || saved.Verified) return saved;
        // An earlier Setup build wrote this file before the health check. Only a service that
        // reached automatic start passed that check; anything else is an unfinished first install.
        return ServiceStartsAutomatically(role) ? saved : null;
    }

    /// <summary>True when a first install was started on this PC but never passed its health check.</summary>
    public static bool HasUnfinishedInstall(MachineRole role) => role == MachineRole.Agent ? AgentInstallUnfinished() : ReadInstallation(role) is null
        && (File.Exists(InstallationPath(role)) || File.Exists(Path.Combine(Root(role), ConfigFile)) || OwnsService(role));

    public static string[] SqlInstances()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Microsoft SQL Server\Instance Names\SQL");
        return (key?.GetValueNames() ?? []).OrderBy(n => n != "SQLEXPRESS").ThenBy(n => n).ToArray();
    }

    public static async Task<List<LabOption>> ReadLabsAsync(ServerPairing pairing)
    {
        using var client = new HttpClient(ServerTls.CreateHandler(pairing.CertificateSha256))
        {
            BaseAddress = new Uri(pairing.ServerUrl),
            Timeout = TimeSpan.FromSeconds(12)
        };
        client.DefaultRequestHeaders.Add("X-Sync-Key", pairing.SyncKey);
        return await client.GetFromJsonAsync<List<LabOption>>("api/sync/laboratories", WebJson) ?? [];
    }

    public static ServerPairing ReadPairing()
    {
        var server = ReadInstallation(MachineRole.Server) ?? throw new InvalidOperationException("Install the Server role first.");
        var config = JsonNode.Parse(File.ReadAllText(Path.Combine(Root(MachineRole.Server), ConfigFile)));
        var key = config?["Sync"]?["ApiKey"]?.GetValue<string>()
            ?? throw new InvalidOperationException("The installed Server has no pairing key.");
        return new ServerPairing(server.Url, key, server.CertificateSha256);
    }

    public static string CertificatePath(MachineRole role) => Path.Combine(Root(role), "labtrack.cer");

    public static async Task<Installation> InstallAsync(InstallRequest request, IProgress<string> progress)
    {
        var role = request.Role;
        var previous = ReadInstallation(role);
        var serviceName = ServiceName(role);
        var url = previous?.Url ?? request.Url;
        var port = new Uri(url).Port;
        var createdDatabase = false;

        if (previous is null)
        {
            if (ServiceExists(serviceName))
            {
                if (!OwnsService(role))
                    throw new InvalidOperationException($"A service named {serviceName} already exists. Its configuration is managed separately.");
                progress.Report("Removing the service left by an unfinished installation…");
                await RemoveServiceAsync(role);
            }
            EnsurePortIsFree(port);
            if (role == MachineRole.Server)
            {
                progress.Report("Preparing the local SQL Server database…");
                createdDatabase = await PrepareSqlAsync(request, progress);
            }
            // The certificate of an unfinished attempt may sit in another folder than the one chosen now.
            TrustCertificate(role, add: false);
            UseFolder(role, request.Folder);
        }

        var root = Root(role);
        Directory.CreateDirectory(root);
        Protect(root, role, FileSystemRights.ReadAndExecute, restrictInheritance: true);
        var data = Path.Combine(root, role == MachineRole.Server ? "App_Data" : "data");
        Directory.CreateDirectory(data);
        Protect(data, role, FileSystemRights.Modify, restrictInheritance: false);

        // No release is in use until an installation is recorded, so these are leftovers of failed attempts.
        if (previous is null)
        {
            foreach (var leftover in Directory.GetDirectories(root, "release-*")) DeleteDirectory(leftover);
            TrustCertificate(role, add: false);
        }

        var release = "release-" + Guid.NewGuid().ToString("N");
        var stage = Path.Combine(root, release);
        var trusted = false;
        var firewall = false;
        try
        {
            progress.Report("Unpacking the LabTrack application…");
            ExtractRole(role, stage);
            var next = previous is null
                ? new Installation(url, release, ConfigureNew(request, root, data), Verified: true)
                : previous with { Release = release, Verified = true };
            if (previous is not null) EnableOfflineConfirmation(role, root);

            if (request.TrustLocalCertificate)
            {
                TrustCertificate(role, add: true);
                trusted = true;
            }

            if (request.AllowLan)
            {
                await AllowFirewallAsync(role, port);
                firewall = true;
            }

            progress.Report("Starting the LabTrack Windows service…");
            if (ServiceExists(serviceName))
            {
                await StopServiceAsync(role);
                await RunAsync("sc.exe", ["config", serviceName, "binPath=", ServiceCommand(role, stage)]);
            }
            else await CreateServiceAsync(role, stage);
            using (var controller = new ServiceController(serviceName)) controller.Start();
            await WaitForAppAsync(next, role, previous is null ? HealthCheck.FirstInstall : HealthCheck.Update);
            await RunAsync("sc.exe", ["config", serviceName, "start=", "auto"]);

            // Only a release that answered its health check is recorded as installed.
            WriteJson(InstallationPath(role), next);
            if (role == MachineRole.Server)
            {
                var settings = JsonNode.Parse(File.ReadAllText(Path.Combine(root, ConfigFile)))!.AsObject();
                var removedPassword = settings["BootstrapAdmin"]?.AsObject().Remove("Password") == true;
                if (removedPassword | settings.Remove("DemoData"))
                    WriteJson(Path.Combine(root, ConfigFile), settings);
            }
            return next;
        }
        catch (Exception error)
        {
            progress.Report(previous is null ? "Cleaning up the unfinished installation…" : "Restoring the previous LabTrack release…");
            string outcome;
            try
            {
                outcome = previous is null
                    ? await UndoFirstInstallAsync(role, stage, trusted, firewall ? port : null, createdDatabase ? request : null)
                    : await RestorePreviousAsync(role, previous, stage);
            }
            catch (Exception cleanupError)
            {
                outcome = "Setup could not finish cleaning up: " + cleanupError.Message;
            }
            throw new InvalidOperationException(error.Message + Environment.NewLine + Environment.NewLine + outcome, error);
        }
    }

    /// <summary>Moves an installed role to a new advertised address, keeping its data, keys, and port.</summary>
    public static Task<Installation> ChangeAddressAsync(MachineRole role, string host, IProgress<string> progress)
    {
        var installed = ReadInstallation(role) ?? throw new InvalidOperationException("Install this role first.");
        var uri = new Uri(LocalNetwork.HttpsUrl(host, new Uri(installed.Url).Port));
        if (uri.AbsoluteUri == installed.Url) throw new InvalidOperationException("LabTrack already uses this address.");
        return ChangeAddressCoreAsync(role, uri, progress);
    }

    private static async Task<Installation> ChangeAddressCoreAsync(MachineRole role, Uri uri, IProgress<string> progress)
    {
        // A new network is often a Public one: renew the firewall rule so it covers every network type.
        await AllowFirewallAsync(role, uri.Port);
        return await ReconfigureAsync(role, progress, HealthCheck.Rollback, (current, settings) =>
        {
            var fingerprint = current.CertificateSha256;
            // The certificate always names this computer, so moving to the computer name keeps it and every pairing.
            if (!CertificateCovers(role, uri.Host))
            {
                var trusted = IsTrusted(role);
                TrustCertificate(role, add: false);
                (var password, fingerprint) = CreateCertificate(role, uri);
                settings["Kestrel"]!["Endpoints"]!["Https"]!["Certificate"]!["Password"] = password;
                if (trusted) TrustCertificate(role, add: true);
            }
            return current with { Url = uri.AbsoluteUri, CertificateSha256 = fingerprint };
        });
    }

    /// <summary>Points an installed Master PC at the Server described by a newly exported pairing file.</summary>
    public static Task<Installation> RepairAsync(ServerPairing pairing, IProgress<string> progress) =>
        ReconfigureAsync(MachineRole.Master, progress, HealthCheck.FirstInstall, (current, settings) =>
        {
            var sync = settings["Sync"]!.AsObject();
            sync["ServerUrl"] = pairing.ServerUrl;
            sync["ApiKey"] = pairing.SyncKey;
            sync["ServerCertificateSha256"] = pairing.CertificateSha256;
            return current;
        });

    /// <summary>True when the installed certificate is already valid for this hostname or IP address.</summary>
    public static bool CertificateCovers(MachineRole role, string host)
    {
        using var cert = X509CertificateLoader.LoadCertificateFromFile(CertificatePath(role));
        return cert.MatchesHostname(host, allowWildcards: false, allowCommonName: false);
    }

    // Applies a settings change to an installed role and restarts it. If the service does not come back
    // healthy, the earlier settings and certificate are put back and the service is started again.
    private static async Task<Installation> ReconfigureAsync(MachineRole role, IProgress<string> progress, HealthCheck check,
        Func<Installation, JsonObject, Installation> change)
    {
        var current = ReadInstallation(role) ?? throw new InvalidOperationException("Install this role first.");
        var root = Root(role);
        var serviceName = ServiceName(role);
        var config = Path.Combine(root, ConfigFile);
        string[] files = [config, Path.Combine(root, "labtrack.pfx"), CertificatePath(role)];
        var wasTrusted = IsTrusted(role);
        foreach (var file in files) File.Copy(file, file + ".previous", overwrite: true);
        try
        {
            var settings = JsonNode.Parse(File.ReadAllText(config))!.AsObject();
            var next = change(current, settings);
            progress.Report("Restarting the LabTrack Windows service…");
            await StopServiceAsync(role);
            WriteJson(config, settings);
            using (var controller = new ServiceController(serviceName)) controller.Start();
            await WaitForAppAsync(next, role, check);
            WriteJson(InstallationPath(role), next);
            foreach (var file in files) File.Delete(file + ".previous");
            return next;
        }
        catch (Exception error)
        {
            progress.Report("Restoring the previous settings…");
            string outcome;
            try
            {
                await StopServiceAsync(role);
                TrustCertificate(role, add: false);
                foreach (var file in files) File.Move(file + ".previous", file, overwrite: true);
                if (wasTrusted) TrustCertificate(role, add: true);
                using (var controller = new ServiceController(serviceName)) controller.Start();
                await WaitForAppAsync(current, role, HealthCheck.Rollback);
                outcome = $"The previous settings were restored and LabTrack is responding at {current.Url}";
            }
            catch (Exception restoreError)
            {
                outcome = "The previous settings were put back, but LabTrack did not start: " + restoreError.Message;
            }
            throw new InvalidOperationException(error.Message + Environment.NewLine + Environment.NewLine + outcome, error);
        }
    }

    private static bool IsTrusted(MachineRole role)
    {
        if (!File.Exists(CertificatePath(role))) return false;
        using var cert = X509CertificateLoader.LoadCertificateFromFile(CertificatePath(role));
        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly);
        return store.Certificates.Find(X509FindType.FindByThumbprint, cert.Thumbprint, validOnly: false).Count > 0;
    }

    /// <summary>Attendance a Master PC has recorded offline and not yet sent to the Server.</summary>
    public static int QueuedAttendance(MachineRole role)
    {
        var queue = Path.Combine(Root(role), "data", "queue.json");
        if (role != MachineRole.Master || !File.Exists(queue)) return 0;
        try { return JsonNode.Parse(File.ReadAllText(queue)) is JsonArray records ? records.Count : 0; }
        catch (Exception error) when (error is JsonException or IOException) { return 0; }
    }

    /// <summary>
    /// Removes an installed role: its service, program files, settings, certificate trust, and firewall rule.
    /// The data folder is removed only on request, and the SQL database is never touched.
    /// </summary>
    public static async Task UninstallAsync(MachineRole role, bool removeData, IProgress<string> progress)
    {
        var root = Root(role);
        var installed = ReadInstallation(role);
        var serviceName = ServiceName(role);
        if (ServiceExists(serviceName))
        {
            if (!OwnsService(role))
                throw new InvalidOperationException($"The {serviceName} service was not installed by Setup, so Setup does not remove it.");
            progress.Report("Removing the LabTrack Windows service…");
            await RemoveServiceAsync(role);
        }
        TrustCertificate(role, add: false);
        if (installed is not null)
        {
            await RemoveFirewallAsync(role, new Uri(installed.Url).Port);
            await RemoveNetBirdFirewallAsync(role, new Uri(installed.Url).Port); // NetBird itself stays installed
        }

        progress.Report("Removing the LabTrack files…");
        if (Directory.Exists(root))
        {
            if ((new DirectoryInfo(root).Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The LabTrack installation folder cannot be a junction or symbolic link.");
            foreach (var release in Directory.GetDirectories(root, "release-*")) DeleteDirectory(release);
            // The role folder itself only holds Setup's own files: settings, certificate, and the installation record.
            foreach (var file in Directory.GetFiles(root)) File.Delete(file);
            if (removeData) DeleteDirectory(Path.Combine(root, role == MachineRole.Server ? "App_Data" : "data"));
            if (Directory.GetDirectories(root, "release-*").Length > 0)
                throw new InvalidOperationException("LabTrack was removed, but some program files are still in use. Restart this PC, then delete " + root);
            if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
        }

        // While the data is kept, the folder stays remembered so a later install finds it again.
        if (removeData)
        {
            using var key = Registry.LocalMachine.OpenSubKey(RegistryPath, writable: true);
            key?.DeleteValue(role + "Folder", throwOnMissingValue: false);
            if (key is { ValueCount: 0, SubKeyCount: 0 }) Registry.LocalMachine.DeleteSubKey(RegistryPath, throwOnMissingSubKey: false);
        }
    }

    // A failed first install leaves nothing that marks this PC as installed or blocks another attempt.
    // An existing SQL database and the data folder (attachments, queued attendance) are kept. A database
    // that this same attempt created is removed again, so the same name can be used for the next attempt.
    private static async Task<string> UndoFirstInstallAsync(MachineRole role, string stage, bool trusted, int? firewallPort,
        InstallRequest? createdDatabase)
    {
        var root = Root(role);
        if (ServiceExists(ServiceName(role)) && OwnsService(role)) await RemoveServiceAsync(role);
        if (trusted) TrustCertificate(role, add: false);
        if (firewallPort is { } port) await RemoveFirewallAsync(role, port);
        // The settings file holds the initial administrator password and the certificate's private-key password.
        foreach (var file in new[] { InstallationPath(role), Path.Combine(root, ConfigFile), Path.Combine(root, "labtrack.pfx"), CertificatePath(role) })
            File.Delete(file);
        DeleteDirectory(stage);
        var database = "";
        if (createdDatabase is not null)
        {
            try
            {
                SqlConnection.ClearAllPools();
                await using var connection = new SqlConnection(SqlConnectionString(createdDatabase.Instance, "master"));
                await connection.OpenAsync();
                await using var drop = new SqlCommand($"""
                    IF DB_ID(@name) IS NOT NULL
                    BEGIN
                        ALTER DATABASE [{createdDatabase.Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        DROP DATABASE [{createdDatabase.Database}];
                    END
                    """, connection);
                drop.Parameters.AddWithValue("@name", createdDatabase.Database);
                await drop.ExecuteNonQueryAsync();
                database = $" The new database {createdDatabase.Database} was removed again.";
            }
            catch (SqlException)
            {
                database = $" The new database {createdDatabase.Database} could not be removed; choose to reuse it or type another name.";
            }
        }
        return "Nothing was recorded as installed, and existing LabTrack data was kept." + database + " Correct the settings and select Install again.";
    }

    private static async Task<string> RestorePreviousAsync(MachineRole role, Installation previous, string stage)
    {
        const string kept = "The database, attachments, and queued attendance were kept.";
        var serviceName = ServiceName(role);
        var working = Path.Combine(Root(role), previous.Release);
        if (ServiceExists(serviceName)) await StopServiceAsync(role);
        DeleteDirectory(stage);
        if (!File.Exists(Path.Combine(working, ExeName(role))))
            return $"The files of the previous release are missing, so it could not be restored. {kept}";
        try
        {
            if (ServiceExists(serviceName))
                await RunAsync("sc.exe", ["config", serviceName, "binPath=", ServiceCommand(role, working), "start=", "auto"]);
            else await CreateServiceAsync(role, working, "auto");
            using (var controller = new ServiceController(serviceName)) controller.Start();
            await WaitForAppAsync(previous, role, HealthCheck.Rollback);
        }
        catch (Exception error)
        {
            return $"The service was pointed back at the previous release, but that release did not start: {error.Message} {kept}";
        }
        return $"The previous release was restored and is responding at {previous.Url} {kept}";
    }

    private static bool ServiceExists(string serviceName) => ServiceController.GetServices()
        .Any(service => service.ServiceName.Equals(serviceName, StringComparison.OrdinalIgnoreCase));

    private static RegistryKey? ServiceKey(MachineRole role) =>
        Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{ServiceName(role)}");

    // Setup only ever points its services at an application inside a "release-<id>" folder.
    private static bool OwnsService(MachineRole role)
    {
        using var key = ServiceKey(role);
        return key?.GetValue("ImagePath") is string command
            && Regex.IsMatch(command, $@"^""[^""]+\\release-[0-9a-f]{{32}}\\{Regex.Escape(ExeName(role))}"" ", RegexOptions.IgnoreCase);
    }

    private static bool ServiceStartsAutomatically(MachineRole role)
    {
        using var key = ServiceKey(role);
        return OwnsService(role) && key?.GetValue("Start") is 2;
    }

    private static Task CreateServiceAsync(MachineRole role, string stage, string start = "demand") => RunAsync("sc.exe",
        ["create", ServiceName(role), "binPath=", ServiceCommand(role, stage), "start=", start, "obj=", IdentityName(role),
            "DisplayName=", role == MachineRole.Server ? "LabTrack Server" : "LabTrack Master PC"]);

    private static async Task StopServiceAsync(MachineRole role)
    {
        using (var controller = new ServiceController(ServiceName(role)))
        {
            try
            {
                if (controller.Status != ServiceControllerStatus.Stopped)
                {
                    if (controller.Status != ServiceControllerStatus.StopPending) controller.Stop();
                    controller.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                }
            }
            // A service that is still starting or has hung refuses the stop request; its process is ended below.
            catch (Exception error) when (error is InvalidOperationException or System.ServiceProcess.TimeoutException) { }
        }

        try { Process.EnterDebugMode(); } catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName(role))))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName.StartsWith(Root(role) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) != true) continue;
                    process.Kill();
                    await process.WaitForExitAsync();
                }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        }
    }

    private static async Task RemoveServiceAsync(MachineRole role)
    {
        var serviceName = ServiceName(role);
        await StopServiceAsync(role);
        await RunAsync("sc.exe", ["delete", serviceName], allowedExitCodes: [1060, 1072]);
        // Windows finishes the removal only when every open handle to the service is closed.
        for (var attempt = 0; attempt < 40; attempt++)
        {
            if (!ServiceExists(serviceName)) return;
            await Task.Delay(500);
        }
        throw new InvalidOperationException($"Windows has not finished removing the earlier {serviceName} service. "
            + "Close the Services console and Task Manager, or restart this PC, then run Setup again.");
    }

    private static void EnsurePortIsFree(int port)
    {
        try
        {
            using var listener = new System.Net.Sockets.TcpListener(IPAddress.Any, port) { ExclusiveAddressUse = true };
            listener.Start();
        }
        catch (System.Net.Sockets.SocketException)
        {
            throw new InvalidOperationException($"Port {port} is already in use on this PC. Choose another HTTPS port, or stop the program that is using it.");
        }
    }

    private static void TrustCertificate(MachineRole role, bool add)
    {
        if (!File.Exists(CertificatePath(role))) return;
        using var cert = X509CertificateLoader.LoadCertificateFromFile(CertificatePath(role));
        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        if (add) store.Add(cert);
        else store.Remove(cert);
    }

    private static void DeleteDirectory(string path)
    {
        // The service's files stay locked for a moment after its process ends.
        for (var attempt = 0; attempt < 10 && Directory.Exists(path); attempt++)
        {
            try { Directory.Delete(path, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Thread.Sleep(500); }
        }
    }

    private static string ConfigureNew(InstallRequest request, string root, string data)
    {
        var uri = new Uri(request.Url);
        var pfx = Path.Combine(root, "labtrack.pfx");
        var (certificatePassword, fingerprint) = CreateCertificate(request.Role, uri);
        var settings = new Dictionary<string, object>
        {
            ["Kestrel"] = new { Endpoints = new { Https = new { Url = $"https://0.0.0.0:{uri.Port}",
                Certificate = new { Path = pfx, Password = certificatePassword } } } }
        };
        if (request.Role == MachineRole.Server)
        {
            settings["ConnectionStrings"] = new { DefaultConnection = SqlConnectionString(request.Instance, request.Database) };
            settings["Jwt"] = new { Key = RandomSecret(), Issuer = "LabTrack", Audience = "LabTrack", ExpiryMinutes = 480 };
            settings["Sync"] = new { ApiKey = RandomSecret(), OfflineConfirmation = new { Enabled = true } };
            settings["BootstrapAdmin"] = new { RequireConfiguredPassword = true, request.Password };
            // Optional: without it the Server runs normally and only the weekly reminder emails are off.
            if (request.Email is not null) settings["Email"] = request.Email.ToJson();
            // Seeds the capstone demo data on the first start only; removed again once the Server answers.
            if (request.DemoData) settings["DemoData"] = new { Seed = true };
        }
        else
        {
            var pairing = request.Pairing!;
            settings["Sync"] = new
            {
                pairing.ServerUrl, ApiKey = pairing.SyncKey, request.Lab!.LabId,
                ServerCertificateSha256 = pairing.CertificateSha256,
                DataDirectory = data,
                EnableOfflineConfirmation = true
            };
        }
        WriteJson(Path.Combine(root, ConfigFile), settings);
        return fingerprint;
    }

    // Writes a new HTTPS certificate for the advertised address and returns its file password and SHA-256 fingerprint.
    private static (string Password, string Sha256) CreateCertificate(MachineRole role, Uri uri)
    {
        var password = RandomSecret();
        using var key = RSA.Create(2048);
        var certRequest = new CertificateRequest($"CN={uri.Host}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddDnsName(Environment.MachineName);
        if (IPAddress.TryParse(uri.Host, out var address)) names.AddIpAddress(address);
        else names.AddDnsName(uri.Host);
        certRequest.CertificateExtensions.Add(names.Build());
        certRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        certRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        certRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        using var cert = certRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow.AddYears(2));
        File.WriteAllBytes(Path.Combine(Root(role), "labtrack.pfx"), cert.Export(X509ContentType.Pfx, password));
        File.WriteAllBytes(CertificatePath(role), cert.Export(X509ContentType.Cert));
        return (password, cert.GetCertHashString(HashAlgorithmName.SHA256));
    }

    // An installation made before offline faculty confirmation shipped gets it switched on by its next update.
    // A value that is already there, including false, is left as the administrator set it.
    private static void EnableOfflineConfirmation(MachineRole role, string root)
    {
        var path = Path.Combine(root, ConfigFile);
        var settings = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        if (settings["Sync"] is not JsonObject sync) return;
        if (role == MachineRole.Server)
        {
            if (sync["OfflineConfirmation"] is not null) return;
            sync["OfflineConfirmation"] = new JsonObject { ["Enabled"] = true };
        }
        else
        {
            if (sync["EnableOfflineConfirmation"] is not null) return;
            sync["EnableOfflineConfirmation"] = true;
        }
        WriteJson(path, settings);
    }

    private static string RandomSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static void Protect(string path, MachineRole role, FileSystemRights rights, bool restrictInheritance)
    {
        var directory = new DirectoryInfo(path);
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The LabTrack installation folder cannot be a junction or symbolic link.");
        var acl = directory.GetAccessControl();
        const InheritanceFlags children = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        if (restrictInheritance)
        {
            acl.SetAccessRuleProtection(true, false);
            foreach (var sid in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
                acl.SetAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                    children, PropagationFlags.None, AccessControlType.Allow));
        }
        acl.SetAccessRule(new FileSystemAccessRule(ServiceIdentity(role), rights, children, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(acl);
    }

    private static string ServiceCommand(MachineRole role, string stage)
    {
        var command = $"\"{Path.Combine(stage, ExeName(role))}\" --contentRoot \"{Root(role)}\" --environment Production";
        return role == MachineRole.Server ? command + $" --webroot \"{Path.Combine(stage, "wwwroot")}\"" : command;
    }

    private static void ExtractRole(MachineRole role, string stage)
    {
        using var package = Assembly.GetExecutingAssembly().GetManifestResourceStream("LabTrack.Payload.zip")
            ?? throw new InvalidOperationException("This installer was built without a LabTrack payload.");
        using var zip = new ZipArchive(package, ZipArchiveMode.Read);
        var prefix = role + "/";
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || name.EndsWith('/')) continue;
            var target = Path.GetFullPath(Path.Combine(stage, name[prefix.Length..]));
            if (!target.StartsWith(stage + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid file path in the installer payload.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target);
        }
        if (!File.Exists(Path.Combine(stage, ExeName(role))))
            throw new InvalidDataException("The selected role is missing from the installer payload.");
    }

    private static async Task WaitForAppAsync(Installation installation, MachineRole role, HealthCheck check)
    {
        using var client = new HttpClient(ServerTls.CreateHandler(installation.CertificateSha256))
        {
            Timeout = TimeSpan.FromSeconds(3)
        };
        using var controller = new ServiceController(ServiceName(role));
        var started = DateTime.Now;
        var port = new Uri(installation.Url).Port;
        var path = role == MachineRole.Server ? "/" : "/health";
        // A new Master PC must fetch its first snapshot; the service retries the Server every 30 seconds.
        var firstSnapshot = role == MachineRole.Master && check == HealthCheck.FirstInstall;
        // The Server applies database migrations, and possibly the demo data, before it answers.
        var limit = DateTime.UtcNow.AddSeconds(firstSnapshot ? 90 : role == MachineRole.Server && check != HealthCheck.Rollback ? 240 : 60);
        var responding = false;
        while (DateTime.UtcNow < limit)
        {
            try
            {
                using var response = await client.GetAsync($"https://localhost:{port}{path}");
                if (response.IsSuccessStatusCode)
                {
                    // After a failed update the Server may be unreachable, so the restored release only has to answer.
                    if (role == MachineRole.Server || check == HealthCheck.Rollback) return;
                    responding = true;
                    var health = await response.Content.ReadFromJsonAsync<JsonElement>();
                    var hasSnapshot = health.TryGetProperty("snapshotGeneratedAtUtc", out var snapshot) && snapshot.ValueKind == JsonValueKind.String;
                    // A snapshot file kept from an earlier attempt does not prove these settings reach the Server.
                    var synced = health.TryGetProperty("lastSuccessUtc", out var success) && success.ValueKind == JsonValueKind.String;
                    if (hasSnapshot && (synced || !firstSnapshot)) return;
                }
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException) { }
            controller.Refresh();
            if (controller.Status == ServiceControllerStatus.Stopped)
                throw new InvalidOperationException(("The LabTrack service stopped while it was starting. " + StartupError(role, started)).Trim());
            await Task.Delay(1000);
        }
        throw new InvalidOperationException(responding
            ? "The Master PC service is running but has not received a snapshot from the Server. Check that the Server is running and reachable from this PC and that the laboratory is still active. Export a new pairing file if the Server was reinstalled."
            : ("LabTrack did not respond over HTTPS. Check the Windows Application log, the SQL instance, and whether the port is in use. " + StartupError(role, started)).Trim());
    }

    // The reason the service gave for stopping, from the Windows Application log.
    private static string StartupError(MachineRole role, DateTime since)
    {
        try
        {
            using var log = new EventLog("Application");
            var entries = log.Entries;
            for (int index = entries.Count - 1, read = 0; index >= 0 && read < 300; index--, read++)
            {
                using var entry = entries[index];
                if (entry.TimeGenerated < since.AddSeconds(-5)) break;
                if (entry.EntryType != EventLogEntryType.Error || !entry.Message.Contains(Path.GetFileNameWithoutExtension(ExeName(role)), StringComparison.OrdinalIgnoreCase))
                    continue;
                var message = entry.Message;
                var detail = message.IndexOf("Exception Info:", StringComparison.Ordinal);
                if (detail >= 0) message = message[(detail + 15)..];
                message = message.Trim().Split('\n')[0].Trim();
                return "Windows reported: " + (message.Length > 400 ? message[..400] + "…" : message);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or System.Security.SecurityException or ArgumentException) { }
        return "";
    }

    private static string FirewallRule(MachineRole role, int port) => $"LabTrack {role} HTTPS ({port})";

    private static async Task AllowFirewallAsync(MachineRole role, int port)
    {
        await RemoveFirewallAsync(role, port);
        await RunAsync("netsh.exe", ["advfirewall", "firewall", "add", "rule", $"name={FirewallRule(role, port)}", "dir=in", "action=allow",
            // Every network type: Windows marks a new Wi-Fi or phone hotspot as Public, and a rule for Private
            // networks only would then block the lab's own PCs. Only computers on the same local subnet are let in.
            "protocol=TCP", $"localport={port}", "remoteip=localsubnet", "profile=any"]);
    }

    private static Task RemoveFirewallAsync(MachineRole role, int port) => RunAsync("netsh.exe",
        ["advfirewall", "firewall", "delete", "rule", $"name={FirewallRule(role, port)}"], allowFailure: true);

    private static string SqlConnectionString(string instance, string database) => new SqlConnectionStringBuilder
    {
        DataSource = instance.Equals("MSSQLSERVER", StringComparison.OrdinalIgnoreCase) ? "lpc:." : $@"lpc:.\{instance}",
        InitialCatalog = database, IntegratedSecurity = true, TrustServerCertificate = true,
        Encrypt = SqlConnectionEncryptOption.Optional, ConnectTimeout = 10
    }.ConnectionString;

    // Returns true when the database did not exist and was created for this installation.
    private static async Task<bool> PrepareSqlAsync(InstallRequest request, IProgress<string> progress)
    {
        if (!Regex.IsMatch(request.Instance, "^[a-zA-Z0-9_]{1,16}$") || !Regex.IsMatch(request.Database, "^[a-zA-Z0-9_]{1,80}$")
            || new[] { "master", "tempdb", "model", "msdb" }.Contains(request.Database, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Enter a local SQL instance and a LabTrack database name using only letters, digits, and underscores.");
        if (!SqlInstances().Contains(request.Instance, StringComparer.OrdinalIgnoreCase))
        {
            if (request.SqlMedia is null)
                throw new InvalidOperationException("SQL Server is not installed on this PC. Put SQLEXPR_x64_ENU.exe next to LabTrackSetup.exe, or choose it in Setup.");
            await VerifySqlMediaAsync(request.SqlMedia);
            // Microsoft's offline package (SQLEXPR_x64_ENU.exe) is unpacked first; extracted media is used as it is.
            var setupExe = request.SqlMedia;
            string? unpacked = null;
            try
            {
                if (!Path.GetFileName(setupExe).Equals("setup.exe", StringComparison.OrdinalIgnoreCase))
                {
                    progress.Report("Unpacking SQL Server Express (about a minute)…");
                    unpacked = Path.Combine(Path.GetTempPath(), "LabTrack-SQL-" + Guid.NewGuid().ToString("N"));
                    await RunAsync(setupExe, ["/q", "/x:" + unpacked]);
                    setupExe = Path.Combine(unpacked, "setup.exe");
                    if (!File.Exists(setupExe))
                        throw new InvalidOperationException($"{Path.GetFileName(request.SqlMedia)} did not contain SQL Server setup.exe. Use Microsoft's SQL Server Express package SQLEXPR_x64_ENU.exe.");
                    await VerifySqlMediaAsync(setupExe);
                }
                progress.Report("Installing SQL Server Express. This takes 10 to 20 minutes: keep this window open…");
                await RunAsync(setupExe, ["/QS", "/ACTION=Install", "/FEATURES=SQLEngine", $"/INSTANCENAME={request.Instance}",
                    $"/SQLSYSADMINACCOUNTS={WindowsIdentity.GetCurrent().Name}", "/IACCEPTSQLSERVERLICENSETERMS",
                    "/UpdateEnabled=False", "/TCPENABLED=0"], allowedExitCodes: [3010]);
            }
            finally
            {
                if (unpacked is not null)
                    try { Directory.Delete(unpacked, recursive: true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            progress.Report("Preparing the local SQL Server database…");
        }

        var sqlService = request.Instance.Equals("MSSQLSERVER", StringComparison.OrdinalIgnoreCase)
            ? "MSSQLSERVER" : $"MSSQL${request.Instance}";
        using var controller = new ServiceController(sqlService);
        if (controller.Status == ServiceControllerStatus.Stopped) controller.Start();
        controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));

        await using var connection = new SqlConnection(SqlConnectionString(request.Instance, "master"));
        await connection.OpenAsync();
        var database = request.Database;
        await using var find = new SqlCommand("SELECT DB_ID(@name)", connection);
        find.Parameters.AddWithValue("@name", database);
        var exists = await find.ExecuteScalarAsync() is not (null or DBNull);
        if (exists && request.RestoreFrom is not null)
            throw new InvalidOperationException($"A database named {database} already exists on this SQL Server. "
                + "Type a different name for the restored database, or choose to reuse the existing one "
                + "(after installing, Restore database… replaces it with a backup).");
        if (request.RestoreFrom is not null)
        {
            await RestoreNewDatabaseAsync(request);
            return true; // a failed first install removes it again, like a new database
        }
        if (exists && request.NewDatabase)
            throw new InvalidOperationException($"A database named {database} already exists on this SQL Server. "
                + "Type a different name for a new, empty database, or choose to reuse the existing one.");
        if (!exists && !request.NewDatabase)
            throw new InvalidOperationException($"There is no database named {database} on this SQL Server. "
                + "Check the name, or choose to create a new database.");
        await using var prepare = new SqlCommand($"IF DB_ID(@name) IS NULL EXEC(N'CREATE DATABASE [{database}]');", connection);
        prepare.Parameters.AddWithValue("@name", database);
        await prepare.ExecuteNonQueryAsync();
        connection.ChangeDatabase(database);
        await GrantServiceAccessAsync(connection);
        return !exists;
    }

    private static Task VerifySqlMediaAsync(string path) => RunAsync("powershell.exe",
        ["-NoProfile", "-NonInteractive", "-Command",
            "$s=Get-AuthenticodeSignature -LiteralPath $env:LABTRACK_SQL_MEDIA; if ($s.Status -ne 'Valid' -or $s.SignerCertificate.Subject -notmatch '(^|, )O=Microsoft Corporation(,|$)') { exit 1 }"],
        environment: new KeyValuePair<string, string>("LABTRACK_SQL_MEDIA", path));

    private static async Task RunAsync(string file, string[] arguments, bool allowFailure = false,
        int[]? allowedExitCodes = null, KeyValuePair<string, string>? environment = null)
    {
        var windowsTool = Path.GetDirectoryName(file) is null or "";
        if (windowsTool)
            file = Path.Combine(Environment.SystemDirectory, file.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase)
                ? @"WindowsPowerShell\v1.0\powershell.exe" : file);
        var info = new ProcessStartInfo(file)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        if (environment is { } variable) info.Environment[variable.Key] = variable.Value;
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {Path.GetFileName(file)}.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await stdout;
        var errors = await stderr;
        if (!allowFailure && process.ExitCode != 0 && allowedExitCodes?.Contains(process.ExitCode) != true)
            throw new InvalidOperationException($"{Path.GetFileName(file)} failed ({process.ExitCode}). {output} {errors}".Trim());
    }

    private static void WriteJson<T>(string path, T data)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(data, Json));
        File.Move(temp, path, overwrite: true);
    }
}
