using System.Text.RegularExpressions;
using LabSyncService;

namespace LabTrack.Setup;

// NetBird: the optional private network that lets LabTrack computers reach each other on any network with
// internet. Setup carries NetBird's official Windows installer (added by Build-Installer.ps1), installs it
// silently, and joins the PC with a setup key typed into Setup. The key is never saved by LabTrack.
// The PC Agent and the Master PC keep using the LAN address first and fall back to NetBird by themselves
// (see NetBirdPeers), so nothing else in their settings changes.
internal static partial class Deployment
{
    private const string NetBirdResource = "LabTrack.NetBird.msi";
    private const string NetBirdRange = "100.64.0.0/10";

    /// <summary>True when this Setup was built with NetBird inside it.</summary>
    public static bool NetBirdBundled => typeof(Deployment).Assembly.GetManifestResourceInfo(NetBirdResource) is not null;

    public static bool NetBirdInstalled => NetBirdPeers.ExePath is not null;

    /// <summary>The NetBird option is offered when Setup can install NetBird or it is already on this PC.</summary>
    public static bool NetBirdAvailable => NetBirdBundled || NetBirdInstalled;

    /// <summary>
    /// The name this PC gets in the NetBird console: labtrack-server, labtrack-master-cl1, labtrack-cl1-pc07.
    /// Only for finding the PCs in the console; LabTrack itself uses the NetBird addresses.
    /// </summary>
    public static string NetBirdHostname(MachineRole role, string? name)
    {
        var suffix = Regex.Replace((name ?? Environment.MachineName).Trim().ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (suffix.Length == 0) suffix = Regex.Replace(Environment.MachineName.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        var hostname = role switch
        {
            MachineRole.Server => "labtrack-server",
            MachineRole.Master => "labtrack-master-" + suffix,
            _ => "labtrack-" + suffix
        };
        return hostname.Length <= 63 ? hostname : hostname[..63].TrimEnd('-');
    }

    /// <summary>
    /// Installs NetBird if it is not on this PC yet, then joins the network with the setup key.
    /// Returns this PC's NetBird address, or null when NetBird has not reported it yet.
    /// </summary>
    public static async Task<string?> JoinNetBirdAsync(string setupKey, string hostname, IProgress<string> progress)
    {
        setupKey = setupKey.Trim();
        if (setupKey.Length == 0) throw new InvalidOperationException("Paste the NetBird setup key, or untick the NetBird option.");

        if (!NetBirdInstalled)
        {
            if (!NetBirdBundled)
                throw new InvalidOperationException("This Setup was built without NetBird. Install NetBird on this PC first, or untick the NetBird option.");
            progress.Report("Installing NetBird…");
            var folder = Path.Combine(Path.GetTempPath(), "LabTrack-NetBird-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var msi = Path.Combine(folder, "netbird.msi");
                await using (var resource = typeof(Deployment).Assembly.GetManifestResourceStream(NetBirdResource)!)
                await using (var file = File.Create(msi))
                    await resource.CopyToAsync(file);
                // AUTOSTART=0: no NetBird window at each sign-in, so students don't see or switch it off.
                // 3010 and 1641: installed, Windows would like a restart later.
                await RunAsync("msiexec.exe", ["/i", msi, "/quiet", "/norestart", "AUTOSTART=0"], allowedExitCodes: [3010, 1641]);
            }
            finally
            {
                try { Directory.Delete(folder, recursive: true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            if (!NetBirdInstalled)
                throw new InvalidOperationException(@"NetBird was installed, but netbird.exe is not in C:\Program Files\NetBird. Restart this PC and run Setup again.");
        }

        var exe = NetBirdPeers.ExePath!;
        // Right after installing, the NetBird service may not be running yet. Starting it when it already runs fails harmlessly.
        try { await NetBirdPeers.RunAsync(exe, ["service", "start"], TimeSpan.FromSeconds(30)); }
        catch (TimeoutException) { }

        progress.Report("Connecting this PC to the NetBird network…");
        // The key goes in a file in this administrator's own temp folder rather than on the command line, where
        // other programs could read it; the file is deleted straight after.
        var keyFile = Path.Combine(Path.GetTempPath(), "labtrack-netbird-" + Guid.NewGuid().ToString("N") + ".key");
        string? problem = null;
        try
        {
            await File.WriteAllTextAsync(keyFile, setupKey);
            var (exitCode, output) = await NetBirdPeers.RunAsync(exe, ["up", "--setup-key-file", keyFile, "--hostname", hostname], TimeSpan.FromSeconds(90));
            if (exitCode != 0) problem = output;
        }
        catch (TimeoutException) { problem = "it did not answer within 90 seconds"; }
        finally
        {
            try { File.Delete(keyFile); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        // A first connection over a slow or relayed network can take longer than "netbird up" waits ("context deadline
        // exceeded"), while NetBird goes on and connects in the background. So what counts is whether it got an address.
        progress.Report(problem is null ? "Waiting for this PC's NetBird address…" : "NetBird is slow to answer; checking whether it connected anyway…");
        for (var attempt = 0; attempt < (problem is null ? 15 : 30); attempt++)
        {
            if ((await NetBirdPeers.StatusAsync())?.OwnAddress is { } address) return address;
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
        if (problem is not null)
            throw new InvalidOperationException("NetBird could not connect this PC. Check that the setup key is complete and not expired, "
                + "that this PC has internet, and that the network does not block NetBird. You can untick the NetBird option and install "
                + $"for the LAN only. NetBird said: {problem}".Trim());
        return null;
    }

    /// <summary>The Server's and Master PC's firewall rule only lets in the local subnet; this adds NetBird computers, on the LabTrack port only.</summary>
    public static async Task AllowNetBirdFirewallAsync(MachineRole role, int port)
    {
        await RemoveNetBirdFirewallAsync(role, port);
        await RunAsync("netsh.exe", ["advfirewall", "firewall", "add", "rule", $"name={NetBirdFirewallRule(role, port)}", "dir=in", "action=allow",
            "protocol=TCP", $"localport={port}", $"remoteip={NetBirdRange}", "profile=any"]);
    }

    private static Task RemoveNetBirdFirewallAsync(MachineRole role, int port) => RunAsync("netsh.exe",
        ["advfirewall", "firewall", "delete", "rule", $"name={NetBirdFirewallRule(role, port)}"], allowFailure: true);

    private static string NetBirdFirewallRule(MachineRole role, int port) => $"LabTrack {role} NetBird ({port})";
}
