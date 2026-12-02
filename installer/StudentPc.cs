using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabSyncService;
using Microsoft.Win32;

namespace LabTrack.Setup;

/// <summary>
/// What a student PC needs to find its laboratory: the Server and Master PC addresses, their public
/// certificates, and the laboratory's workstation names. Exported by the Master PC; it holds no secrets.
/// </summary>
internal record StudentPcFile(int Version, string ServerUrl, string ServerCertificate, string MasterUrl,
    string MasterCertificate, int LabId, string RoomCode, List<string> Workstations, DateTime ExportedAtUtc)
{
    public const string Extension = ".labtrackpc";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Json));

    public static StudentPcFile Open(string path)
    {
        if (new FileInfo(path).Length > 256 * 1024) throw new InvalidDataException("Select a LabTrack student PC file.");
        StudentPcFile? file;
        try { file = JsonSerializer.Deserialize<StudentPcFile>(File.ReadAllText(path)); }
        catch (JsonException) { throw new InvalidDataException("Select a LabTrack student PC file."); }
        if (file is null || file.Version != 1 || file.Workstations is null || file.RoomCode is null)
            throw new InvalidDataException("Select a LabTrack student PC file.");
        Check(file.ServerUrl, file.ServerCertificate, "Server");
        Check(file.MasterUrl, file.MasterCertificate, "Master PC");
        return file;
    }

    // The certificates are added to this PC's trusted roots, so only a LabTrack-style server certificate
    // for the stated address is accepted, never one that could vouch for other sites.
    private static void Check(string? url, string? certificate, string name)
    {
        var invalid = $"The student PC file contains invalid {name} settings. Export it again from the Master PC.";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.AbsolutePath != "/"
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidDataException(invalid);
        try
        {
            using var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(certificate ?? ""));
            var constraints = cert.Extensions.OfType<X509BasicConstraintsExtension>().FirstOrDefault();
            if (constraints is null || constraints.CertificateAuthority || cert.Subject != cert.Issuer
                || !cert.MatchesHostname(uri.Host, allowWildcards: false, allowCommonName: false))
                throw new InvalidDataException(invalid);
            if (cert.NotAfter.ToUniversalTime() <= DateTime.UtcNow)
                throw new InvalidDataException($"The {name} certificate in the student PC file has expired. Export the file again after renewing it.");
        }
        catch (Exception error) when (error is FormatException or CryptographicException) { throw new InvalidDataException(invalid); }
    }

    public string ApiBaseUrl => ServerUrl + "api";
}

/// <summary>The settings Setup writes to the PC Agent's agent.config.json.</summary>
internal record AgentSettings(string ApiBaseUrl, string PcIdentifier, int LabId, bool LockEnabled, string? MasterPcUrl, string? EmergencyCodeHash);

internal record AgentRequest(StudentPcFile? File, string PcIdentifier, string? EmergencyCode, bool LockEnabled, string Folder);

internal static partial class Deployment
{
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "LabTrack Agent";
    private const string AgentConfigFile = "agent.config.json";
    private const string StudentPcCopy = "student-pc.json";

    // ---------- Master PC: export the file each student PC is set up from ----------

    public static async Task<StudentPcFile> CreateStudentPcFileAsync()
    {
        var master = ReadInstallation(MachineRole.Master) ?? throw new InvalidOperationException("Install the Master PC role first.");
        var sync = JsonNode.Parse(File.ReadAllText(Path.Combine(Root(MachineRole.Master), ConfigFile)))?["Sync"]
            ?? throw new InvalidOperationException("The installed Master PC has no Server settings. Pair it again with the Server.");
        var serverUrl = sync["ServerUrl"]!.GetValue<string>();
        var labId = sync["LabId"]!.GetValue<int>();
        var pinned = sync["ServerCertificateSha256"]!.GetValue<string>();

        // The Server's certificate is read from the connection, which only succeeds with the fingerprint this Master PC was paired with.
        X509Certificate2? serverCertificate = null;
        using var handler = ServerTls.CreateHandler(pinned);
        var check = handler.ServerCertificateCustomValidationCallback!;
        handler.ServerCertificateCustomValidationCallback = (message, certificate, chain, errors) =>
        {
            var valid = check(message, certificate, chain, errors);
            if (valid && certificate is not null) serverCertificate ??= X509CertificateLoader.LoadCertificate(certificate.RawData);
            return valid;
        };
        using var client = new HttpClient(handler) { BaseAddress = new Uri(serverUrl), Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.Add("X-Sync-Key", sync["ApiKey"]!.GetValue<string>());

        var labs = await client.GetFromJsonAsync<List<LabOption>>("api/sync/laboratories", WebJson) ?? [];
        var lab = labs.FirstOrDefault(l => l.LabId == labId)
            ?? throw new InvalidOperationException("This Master PC's laboratory is no longer active on the Server.");
        var snapshot = await client.GetFromJsonAsync<JsonElement>($"api/sync/snapshot?labId={labId}", WebJson);
        var workstations = snapshot.TryGetProperty("workstations", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(w => w.GetString()).OfType<string>().Order(StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        if (workstations.Count == 0)
            throw new InvalidOperationException($"Laboratory {lab.RoomCode} has no active workstations. Add the student PCs on the dashboard, then export again.");

        using (serverCertificate)
        {
            if (serverCertificate is null) throw new InvalidOperationException("The Server's certificate could not be read.");
            return new StudentPcFile(1, serverUrl, Convert.ToBase64String(serverCertificate.RawData), master.Url,
                Convert.ToBase64String(File.ReadAllBytes(CertificatePath(MachineRole.Master))), labId, lab.RoomCode,
                workstations, DateTime.UtcNow);
        }
    }

    // ---------- Student PC: the PC Agent ----------

    /// <summary>The file and settings of the installed PC Agent, or nulls before the first install.</summary>
    public static (StudentPcFile? File, AgentSettings? Settings) ReadStudentPc()
    {
        var root = Root(MachineRole.Agent);
        try
        {
            var file = File.Exists(Path.Combine(root, StudentPcCopy)) ? StudentPcFile.Open(Path.Combine(root, StudentPcCopy)) : null;
            var settings = File.Exists(Path.Combine(root, AgentConfigFile))
                ? JsonSerializer.Deserialize<AgentSettings>(File.ReadAllText(Path.Combine(root, AgentConfigFile))) : null;
            return (file, settings);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException) { return (null, null); }
    }

    private static bool AgentInstallUnfinished()
    {
        var root = Root(MachineRole.Agent);
        return ReadInstallation(MachineRole.Agent) is null && Directory.Exists(root) && Directory.GetDirectories(root, "release-*").Length > 0;
    }

    public static async Task<Installation> InstallAgentAsync(AgentRequest request, IProgress<string> progress)
    {
        const MachineRole role = MachineRole.Agent;
        var previous = ReadInstallation(role);
        var (savedFile, savedSettings) = ReadStudentPc();
        var file = request.File ?? savedFile ?? throw new InvalidOperationException("Choose the student PC file exported by this laboratory's Master PC.");
        // The Master PC compares workstation names exactly, so the name is taken as the dashboard spells it.
        var pcName = file.Workstations.FirstOrDefault(w => w.Equals(request.PcIdentifier.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"{request.PcIdentifier.Trim()} is not a workstation of laboratory {file.RoomCode}. "
                + "Choose this PC's name from the list, or add it on the dashboard and export the student PC file again.");

        if (previous is null) UseFolder(role, request.Folder);
        var root = Root(role);
        Directory.CreateDirectory(root);
        ProtectAgentFolder(root);
        if (previous is null) foreach (var leftover in Directory.GetDirectories(root, "release-*")) DeleteDirectory(leftover);

        using var serverCert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(file.ServerCertificate));
        using var masterCert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(file.MasterCertificate));
        var added = new List<X509Certificate2>();
        var release = "release-" + Guid.NewGuid().ToString("N");
        var stage = Path.Combine(root, release);
        var switched = false;
        try
        {
            progress.Report("Trusting the Server and Master PC certificates…");
            foreach (var cert in new[] { serverCert, masterCert })
                if (TrustRoot(cert)) added.Add(cert);

            // The same checks the PC Agent makes, with Windows' normal certificate validation.
            progress.Report($"Checking the connection to {file.ServerUrl}…");
            await CheckReachableAsync(file.ApiBaseUrl + "/agent/health", "the Server",
                "Check that the Server is running and that this PC is on the lab network.");
            progress.Report($"Checking the connection to {file.MasterUrl}…");
            await CheckReachableAsync(file.MasterUrl + "health", "the Master PC",
                "Check that the Master PC is running and that this PC is on the lab network.");

            progress.Report("Unpacking the LabTrack PC Agent…");
            ExtractRole(role, stage);
            var emergency = string.IsNullOrEmpty(request.EmergencyCode) ? savedSettings?.EmergencyCodeHash : HashEmergencyCode(request.EmergencyCode);
            var settings = new AgentSettings(file.ApiBaseUrl, pcName, file.LabId, request.LockEnabled, file.MasterUrl.TrimEnd('/'), emergency);
            WriteJson(Path.Combine(stage, AgentConfigFile), settings);

            // From here the next sign-in starts the new release. A running PC Agent is left alone, so nobody's
            // session is unlocked; it switches over when its user signs out.
            using (var run = Registry.LocalMachine.CreateSubKey(RunKey))
                run.SetValue(RunValue, $"\"{Path.Combine(stage, ExeName(role))}\"");
            switched = true;

            WriteJson(Path.Combine(root, AgentConfigFile), settings);
            file.Save(Path.Combine(root, StudentPcCopy));
            var next = new Installation(file.ServerUrl, release, serverCert.GetCertHashString(HashAlgorithmName.SHA256), Verified: true);
            WriteJson(InstallationPath(role), next);

            // Certificates of an earlier file that this one replaced.
            if (savedFile is not null)
                foreach (var old in new[] { savedFile.ServerCertificate, savedFile.MasterCertificate }
                    .Where(c => c != file.ServerCertificate && c != file.MasterCertificate).Distinct())
                {
                    using var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(old));
                    UntrustRoot(cert);
                }
            foreach (var old in Directory.GetDirectories(root, "release-*").Where(d => !d.EndsWith(release, StringComparison.OrdinalIgnoreCase)))
                TryDeleteDirectory(old);
            return next;
        }
        catch (Exception error) when (!switched)
        {
            progress.Report("Undoing the unfinished changes…");
            foreach (var cert in added) UntrustRoot(cert);
            DeleteDirectory(stage);
            var outcome = previous is null
                ? "Nothing was installed. Correct the problem and select Install again."
                : "The installed PC Agent was left as it was.";
            throw new InvalidOperationException(error.Message + Environment.NewLine + Environment.NewLine + outcome, error);
        }
    }

    public static async Task UninstallAgentAsync(IProgress<string> progress)
    {
        const MachineRole role = MachineRole.Agent;
        var root = Root(role);
        var (file, _) = ReadStudentPc();

        progress.Report("Closing the PC Agent…");
        using (var run = Registry.LocalMachine.OpenSubKey(RunKey, writable: true)) run?.DeleteValue(RunValue, throwOnMissingValue: false);
        await StopAgentsAsync(root);
        ClearKioskPolicies();

        if (file is not null)
            foreach (var certificate in new[] { file.ServerCertificate, file.MasterCertificate }.Distinct())
            {
                using var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(certificate));
                UntrustRoot(cert);
            }

        progress.Report("Removing the LabTrack files…");
        if (Directory.Exists(root))
        {
            if ((new DirectoryInfo(root).Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The LabTrack installation folder cannot be a junction or symbolic link.");
            foreach (var release in Directory.GetDirectories(root, "release-*")) DeleteDirectory(release);
            foreach (var item in Directory.GetFiles(root)) File.Delete(item);
            if (Directory.GetDirectories(root, "release-*").Length > 0)
                throw new InvalidOperationException("The PC Agent was removed, but some of its files are still in use. Restart this PC, then delete " + root);
            if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
        }
        using var key = Registry.LocalMachine.OpenSubKey(RegistryPath, writable: true);
        key?.DeleteValue(role + "Folder", throwOnMissingValue: false);
        if (key is { ValueCount: 0, SubKeyCount: 0 }) Registry.LocalMachine.DeleteSubKey(RegistryPath, throwOnMissingSubKey: false);
    }

    private static async Task CheckReachableAsync(string url, string name, string advice)
    {
        using var client = new HttpClient(new SocketsHttpHandler { ConnectCallback = ConnectIpv4FirstAsync }) { Timeout = TimeSpan.FromSeconds(15) };
        try
        {
            // Computer names on a lab network are often found by multicast lookups, which miss now and then.
            HttpResponseMessage? answer = null;
            for (var attempt = 1; answer is null; attempt++)
            {
                try { answer = await client.GetAsync(url); }
                catch (HttpRequestException error) when (attempt < 3
                    && error.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError)
                {
                    await Task.Delay(1500);
                }
            }
            using var response = answer;
            if (response.IsSuccessStatusCode) return;
            throw new InvalidOperationException($"{name[0..1].ToUpperInvariant()}{name[1..]} answered with an error ({(int)response.StatusCode}) at {url}. {advice}");
        }
        catch (HttpRequestException error) when (error.InnerException is System.Security.Authentication.AuthenticationException)
        {
            throw new InvalidOperationException($"This PC does not accept the certificate of {name} at {url}. "
                + "Its certificate changed after the student PC file was exported: export the file again from the Master PC.");
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException($"This PC could not reach {name} at {url}. {advice}");
        }
    }

    // Same as the PC Agent's Ipv4FirstConnector. A computer name can also return an IPv6 link-local address
    // that LabTrack does not listen on; Windows Firewall drops those attempts silently, so a plain connection
    // waited on it until the request timed out and never tried the IPv4 address that works.
    private static async ValueTask<Stream> ConnectIpv4FirstAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var endpoint = context.DnsEndPoint;
        var addresses = System.Net.IPAddress.TryParse(endpoint.Host, out var literal)
            ? [literal]
            : await System.Net.Dns.GetHostAddressesAsync(endpoint.Host, cancellationToken);
        Exception? last = null;
        foreach (var address in addresses.OrderBy(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1))
        {
            var socket = new System.Net.Sockets.Socket(address.AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attempt.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                await socket.ConnectAsync(new System.Net.IPEndPoint(address, endpoint.Port), attempt.Token);
                return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception error) when (error is System.Net.Sockets.SocketException || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                socket.Dispose();
                last = error;
            }
        }
        throw new HttpRequestException(HttpRequestError.ConnectionError, $"Could not connect to {endpoint.Host}:{endpoint.Port}.", last);
    }

    // The PC Agent runs as the signed-in student, who may read its settings but must not change them.
    private static void ProtectAgentFolder(string root)
    {
        var directory = new DirectoryInfo(root);
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The LabTrack installation folder cannot be a junction or symbolic link.");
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

    /// <summary>Same format the PC Agent checks: PBKDF2-SHA256, 100,000 rounds, stored as "salt:hash".</summary>
    private static string HashEmergencyCode(string code)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(code, salt, 100000, HashAlgorithmName.SHA256, 32);
        return Convert.ToBase64String(salt) + ":" + Convert.ToBase64String(hash);
    }

    /// <summary>Adds a certificate to this PC's trusted roots. Returns false when it was already there.</summary>
    private static bool TrustRoot(X509Certificate2 cert)
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        if (store.Certificates.Find(X509FindType.FindByThumbprint, cert.Thumbprint, validOnly: false).Count > 0) return false;
        store.Add(cert);
        return true;
    }

    // A Server or Master PC installed on this same computer keeps its own certificate trusted.
    private static void UntrustRoot(X509Certificate2 cert)
    {
        foreach (var local in new[] { MachineRole.Server, MachineRole.Master })
        {
            if (ReadInstallation(local) is null || !File.Exists(CertificatePath(local))) continue;
            using var own = X509CertificateLoader.LoadCertificateFromFile(CertificatePath(local));
            if (own.Thumbprint == cert.Thumbprint) return;
        }
        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        store.Remove(cert);
    }

    private static async Task StopAgentsAsync(string root)
    {
        try { Process.EnterDebugMode(); } catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName(MachineRole.Agent))))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) != true) continue;
                    process.Kill();
                    await process.WaitForExitAsync();
                }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        }
    }

    // A PC Agent closed while its lock screen showed leaves Task Manager, Lock, and Change password turned off
    // for that user. They are turned back on for every user signed in to this PC.
    private static void ClearKioskPolicies()
    {
        foreach (var sid in Registry.Users.GetSubKeyNames().Where(s => s.StartsWith("S-1-5-21-", StringComparison.Ordinal) && !s.EndsWith("_Classes", StringComparison.Ordinal)))
        {
            try
            {
                using var key = Registry.Users.OpenSubKey($@"{sid}\Software\Microsoft\Windows\CurrentVersion\Policies\System", writable: true);
                if (key is null) continue;
                foreach (var name in new[] { "DisableTaskMgr", "DisableLockWorkstation", "DisableChangePassword" })
                    key.DeleteValue(name, throwOnMissingValue: false);
            }
            catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
        }
    }

    // A release still in use by a signed-in user is removed by a later Setup run instead.
    private static void TryDeleteDirectory(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
