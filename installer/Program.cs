using System.Diagnostics;
using System.Net.Http;

namespace LabTrack.Setup;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new SetupWindow());
    }
}

internal sealed class SetupWindow : Form
{
    private static readonly Color Maroon = Color.FromArgb(128, 0, 0);
    private readonly ComboBox _role = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _address = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private readonly ComboBox _instance = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private readonly ComboBox _lab = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown _port = new() { Minimum = 1, Maximum = 65535 };
    private readonly TextBox _database = new() { Text = "LabTrackDb" };
    private readonly RadioButton _newDatabase = new() { Text = "Create a new, empty database with this name", Checked = true, AutoSize = true };
    private readonly RadioButton _reuseDatabase = new() { Text = "Reuse an existing LabTrack database (keeps its records and administrator password)", AutoSize = true };
    private readonly RadioButton _restoreDatabase = new() { Text = "Restore a database from a backup file (.bak) made on another LabTrack Server", AutoSize = true, MaximumSize = new Size(480, 0) };
    private readonly TextBox _restoreFile = new() { ReadOnly = true };
    private readonly Button _browseRestore = ActionButton("Choose backup file…");
    private readonly List<Control> _restoreFields = [];
    private readonly List<Control> _databaseControls = [];
    private readonly Button _restoreInstalled = ActionButton("Restore database from a backup file…");
    private readonly Button _demoInstalled = ActionButton("Add demo data…");
    private readonly CheckBox _demoData = new() { Text = "Fill the database with demo data: labs CL1–CL5, sample accounts, classes, and past attendance (for demos and testing)", AutoSize = true, MaximumSize = new Size(480, 0) };
    private readonly Label _databaseInfo = new() { AutoSize = true, MaximumSize = new Size(480, 0), ForeColor = Color.FromArgb(110, 100, 100) };
    private readonly TextBox _adminPassword = PasswordBox();
    private readonly TextBox _pairingPassword = PasswordBox();
    private readonly TextBox _sqlMedia = new() { ReadOnly = true };
    private readonly TextBox _pairingPath = new() { ReadOnly = true };
    private readonly TextBox _folder = new();
    private readonly Button _browseFolder = ActionButton("Choose install folder…");
    private readonly CheckBox _terms = new() { Text = "I accept the Microsoft SQL Server license terms", AutoSize = true };
    private readonly CheckBox _lan = new() { Text = "Allow access from the local subnet on private/domain networks", Checked = true, AutoSize = true };
    private readonly CheckBox _trust = new() { Text = "Trust the certificate generated for this role on this PC", Checked = true, AutoSize = true };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(475, 0) };
    private readonly Button _install = ActionButton("Install");
    private readonly Button _export = ActionButton("Export pairing file");
    private readonly Button _certificate = ActionButton("Export public certificate");
    private readonly Button _open = ActionButton("Open LabTrack");
    private readonly Button _loadLabs = ActionButton("Connect and load laboratories");
    private readonly Button _changeAddress = ActionButton("Change address");
    private readonly Button _uninstall = ActionButton("Uninstall…");
    private readonly Button _repair = ActionButton("Pair again with this file");
    private readonly Button _exportStudent = ActionButton("Export student PC file");
    private readonly TextBox _studentFilePath = new() { ReadOnly = true };
    private readonly ComboBox _pcName = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private readonly TextBox _emergency = PasswordBox();
    private readonly TextBox _emergencyConfirm = PasswordBox();
    private readonly CheckBox _netbird = new()
    {
        Text = "Also connect this PC to the school's NetBird network, so LabTrack keeps working when this PC and the Server are on different networks (optional)",
        AutoSize = true, MaximumSize = new Size(480, 0)
    };
    private readonly TextBox _netbirdKey = PasswordBox();
    private readonly List<Control> _netbirdKeyFields = [];
    private readonly CheckBox _lock = new() { Text = "Lock this PC until a student signs in (turn off only for testing)", Checked = true, AutoSize = true };
    private readonly CheckBox _emailEnabled = new() { Text = "Set up weekly email reminders to faculty (optional, can be done later)", AutoSize = true, MaximumSize = new Size(480, 0) };
    private readonly TextBox _emailAddress = new();
    private readonly TextBox _emailPassword = PasswordBox();
    private readonly TextBox _emailFromName = new() { Text = EmailSettings.DefaultFromName };
    private readonly ComboBox _emailDay = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _emailHour = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _emailCountFrom = new() { PlaceholderText = "yyyy-MM-dd, or empty to count from the start of the semester" };
    private readonly Label _emailPasswordHint = new() { AutoSize = true, MaximumSize = new Size(480, 0), ForeColor = Color.FromArgb(110, 100, 100) };
    private readonly Button _testEmail = ActionButton("Send test email");
    private readonly Button _saveEmail = ActionButton("Save email settings");
    private readonly List<Control> _emailControls = [];
    private readonly List<Control> _emailFields = [];
    private EmailSettings? _installedEmail;
    private readonly List<Control> _pairingControls = [];
    private readonly List<Control> _serverControls = [];
    private readonly List<Control> _masterControls = [];
    private readonly List<Control> _agentControls = [];
    private readonly List<Control> _networkControls = [];
    private ServerPairing? _pairing;
    private StudentPcFile? _studentFile;
    private FlowLayoutPanel? _content;
    private Control[] _order = [];
    private Installation? _existing;
    private bool _busy;

    private MachineRole Role => (MachineRole)_role.SelectedIndex;

    public SetupWindow()
    {
        Text = "LabTrack Setup";
        Size = new Size(575, 735);
        MinimumSize = new Size(565, 635);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(246, 243, 236);
        AutoScaleMode = AutoScaleMode.Dpi;

        var content = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(22, 16, 14, 16)
        };
        Controls.Add(content);
        content.Controls.Add(new Label
        {
            Text = "LabTrack Setup", ForeColor = Maroon, AutoSize = true, Font = new Font("Segoe UI", 22, FontStyle.Bold)
        });
        content.Controls.Add(new Label { Text = "Choose the role for this computer.", AutoSize = true });
        _role.Items.AddRange(["Server", "Master PC", "Student PC"]);
        _role.Width = 480;
        content.Controls.Add(_role);

        AddField(content, "Install folder (LabTrack adds a Server, Master, or Agent subfolder)", _folder);
        content.Controls.Add(_browseFolder);
        _browseFolder.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { InitialDirectory = _folder.Text, ShowNewFolderButton = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) _folder.Text = dialog.SelectedPath;
        };
        AddField(content, "Address other PCs use for this computer (the computer name survives IP changes)", _address, _networkControls);
        content.Controls.Add(_changeAddress);
        AddField(content, "HTTPS port", _port, _networkControls);
        AddField(content, "Local SQL Server instance", _instance, _serverControls);
        AddField(content, "Database name", _database, _serverControls);
        Add(content, _newDatabase, _serverControls);
        Add(content, _reuseDatabase, _serverControls);
        Add(content, _restoreDatabase, _serverControls);
        AddField(content, "Backup file to restore (its accounts, classes, and attendance come with it)", _restoreFile, _restoreFields);
        Add(content, _browseRestore, _restoreFields);
        _serverControls.AddRange(_restoreFields);
        _browseRestore.Click += (_, _) => Browse(_restoreFile, Deployment.BackupFilter);
        Add(content, _demoData, _serverControls);
        foreach (var option in new[] { _newDatabase, _reuseDatabase, _restoreDatabase }) option.CheckedChanged += (_, _) => ShowRestoreFields();
        AddField(content, "Initial password for admin@labtrack.local", _adminPassword, _serverControls);
        var browseSql = ActionButton("Choose SQL Server Express installer…");
        browseSql.Click += (_, _) => Browse(_sqlMedia, "SQL Server Express installer (SQLEXPR*.exe, setup.exe)|SQLEXPR*.exe;setup.exe");
        AddField(content, "SQL Server Express installer for a PC without SQL (filled in by itself when SQLEXPR_x64_ENU.exe is next to LabTrackSetup.exe)", _sqlMedia, _serverControls);
        Add(content, browseSql, _serverControls);
        Add(content, _terms, _serverControls);

        Add(content, new Label { Text = "Email reminders", AutoSize = true, ForeColor = Maroon, Font = new Font("Segoe UI", 11, FontStyle.Bold), Margin = new Padding(3, 14, 0, 0) }, _emailControls);
        Add(content, _emailEnabled, _emailControls);
        _emailDay.Items.AddRange(EmailSettings.Days);
        _emailHour.Items.AddRange(Enumerable.Range(0, 24).Select(h => (object)$"{(h + 11) % 12 + 1}:00 {(h < 12 ? "AM" : "PM")}").ToArray());
        var emailGroup = new List<Control>();
        AddField(content, "Gmail address the reminders are sent from", _emailAddress, emailGroup);
        AddField(content, "Gmail app password (Google Account → Security → App passwords)", _emailPassword, emailGroup);
        Add(content, _emailPasswordHint, emailGroup);
        AddField(content, "Sender name shown in the inbox", _emailFromName, emailGroup);
        AddField(content, "Day the reminders go out", _emailDay, emailGroup);
        AddField(content, "Time they go out (Philippine time)", _emailHour, emailGroup);
        AddField(content, "Count missed classes from (optional)", _emailCountFrom, emailGroup);
        var emailButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        emailButtons.Controls.AddRange([_testEmail, _saveEmail]);
        _emailFields.AddRange(emailGroup);
        _emailControls.AddRange(emailGroup);
        Add(content, emailButtons, _emailControls);
        _emailEnabled.CheckedChanged += (_, _) => ShowEmailFields();
        _testEmail.Click += async (_, _) => await DoAsync(TestEmailAsync);
        _saveEmail.Click += async (_, _) => await DoAsync(SaveEmailAsync);

        Add(content, new Label { Text = "Database", AutoSize = true, ForeColor = Maroon, Font = new Font("Segoe UI", 11, FontStyle.Bold), Margin = new Padding(3, 14, 0, 0) }, _databaseControls);
        Add(content, _databaseInfo, _databaseControls);
        var databaseButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        databaseButtons.Controls.AddRange([_restoreInstalled, _demoInstalled]);
        Add(content, databaseButtons, _databaseControls);
        _restoreInstalled.Click += async (_, _) => await DoAsync(RestoreInstalledAsync);
        _demoInstalled.Click += async (_, _) => await DoAsync(AddDemoDataAsync);

        var browsePairing = ActionButton("Choose pairing file…");
        browsePairing.Click += (_, _) =>
        {
            Browse(_pairingPath, "LabTrack pairing files (*.labtrackpair)|*.labtrackpair");
            _pairing = null;
            _lab.Items.Clear();
        };
        AddField(content, "Pairing file exported by the Server installer", _pairingPath, _pairingControls);
        Add(content, browsePairing, _pairingControls);
        AddField(content, "Pairing password", _pairingPassword, _pairingControls);
        content.Controls.Add(_repair);
        Add(content, _loadLabs, _masterControls);
        AddField(content, "Laboratory", _lab, _masterControls);

        var browseStudent = ActionButton("Choose student PC file…");
        browseStudent.Click += (_, _) => ShowErrors(ChooseStudentPcFile);
        AddField(content, "Student PC file exported by this laboratory's Master PC", _studentFilePath, _agentControls);
        Add(content, browseStudent, _agentControls);
        AddField(content, "This PC's name (as listed under the laboratory's workstations on the dashboard)", _pcName, _agentControls);
        AddField(content, "Staff emergency code for when the Server and Master PC are both down (optional, at least 6 characters)", _emergency, _agentControls);
        AddField(content, "Type the emergency code again", _emergencyConfirm, _agentControls);
        Add(content, _lock, _agentControls);

        Add(content, _lan, _networkControls);
        Add(content, _trust, _networkControls);
        content.Controls.Add(_netbird);
        AddField(content, "NetBird setup key (from the NetBird console; LabTrack does not save it). "
            + "Leave empty if this PC is already connected to NetBird.", _netbirdKey, _netbirdKeyFields);
        _netbird.CheckedChanged += (_, _) => ShowNetBirdFields();
        content.Controls.AddRange([_install, _status]);
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 9, 0, 0) };
        actions.Controls.AddRange([_open, _export, _certificate, _exportStudent]);
        content.Controls.Add(actions);
        content.Controls.Add(_uninstall);
        _content = content;
        _order = content.Controls.Cast<Control>().ToArray();
        Shown += (_, _) => KeepOrder();

        _install.BackColor = Maroon;
        _install.ForeColor = Color.White;
        _install.FlatStyle = FlatStyle.Flat;
        _role.SelectedIndexChanged += (_, _) => SelectRole();
        _loadLabs.Click += async (_, _) => await DoAsync(LoadLabsAsync);
        _install.Click += async (_, _) => await DoAsync(InstallAsync);
        _changeAddress.Click += async (_, _) => await DoAsync(ChangeAddressAsync);
        _repair.Click += async (_, _) => await DoAsync(RepairAsync);
        _uninstall.Click += async (_, _) => await DoAsync(UninstallAsync);
        _export.Click += (_, _) => ShowErrors(ExportPairing);
        _exportStudent.Click += async (_, _) => await DoAsync(ExportStudentPcFileAsync);
        _certificate.Click += (_, _) => ShowErrors(ExportCertificate);
        _open.Click += (_, _) => ShowErrors(() =>
        {
            if (_existing is not null) Process.Start(new ProcessStartInfo(_existing.Url) { UseShellExecute = true });
        });
        FormClosing += (_, eventArgs) => { if (_busy) eventArgs.Cancel = true; };
        _role.SelectedIndex = 0;
    }

    // Build-Installer.ps1 puts Microsoft's SQLEXPR_x64_ENU.exe in dist next to LabTrackSetup.exe. It is not inside
    // Setup: at about 750 MB it would make every student PC's Setup that much larger, and only the Server needs it.
    private static string? SqlExpressNextToSetup()
    {
        var folder = Path.GetDirectoryName(Environment.ProcessPath);
        return folder is null ? null : Directory.EnumerateFiles(folder, "SQLEXPR*.exe").OrderBy(f => f).FirstOrDefault();
    }

    private static TextBox PasswordBox() => new() { UseSystemPasswordChar = true };
    private static Button ActionButton(string text) => new() { Text = text, AutoSize = true, Padding = new Padding(7, 1, 7, 1) };

    private static void AddField(FlowLayoutPanel panel, string label, Control input, List<Control>? group = null)
    {
        Add(panel, new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 0, 0) }, group);
        input.Width = 480;
        Add(panel, input, group);
    }

    private static void Add(FlowLayoutPanel panel, Control item, List<Control>? group)
    {
        panel.Controls.Add(item);
        group?.Add(item);
    }

    private void SelectRole()
    {
        var server = Role == MachineRole.Server;
        var master = Role == MachineRole.Master;
        var agent = Role == MachineRole.Agent;
        _existing = Deployment.ReadInstallation(Role);
        var installedUrl = _existing is null ? null : new Uri(_existing.Url);
        foreach (var control in _serverControls) control.Visible = server && _existing is null;
        foreach (var control in _masterControls) control.Visible = master && _existing is null;
        foreach (var control in _emailControls) control.Visible = server;
        if (server) FillEmail();
        ShowRestoreFields();
        foreach (var control in _databaseControls) control.Visible = server && _existing is not null;
        if (server && _existing is not null)
            _databaseInfo.Text = ShowErrorsQuietly(() => Deployment.InstalledDatabase()) is { } db
                ? $"LabTrack uses the database {db.Database} on SQL Server {db.Instance}. Restoring replaces it with a backup file; a safety copy of the current one is saved first."
                : "Restoring replaces the database with a backup file; a safety copy of the current one is saved first.";
        // An installed Master PC keeps the pairing fields so it can follow a Server whose address changed.
        foreach (var control in _pairingControls) control.Visible = master;
        // An installed student PC keeps its fields so a new file or PC name can be applied with Install update.
        foreach (var control in _agentControls) control.Visible = agent;
        foreach (var control in _networkControls) control.Visible = !agent;
        _repair.Visible = master && _existing is not null;
        _changeAddress.Visible = !agent && _existing is not null;
        _uninstall.Visible = _existing is not null;
        _address.Items.Clear();
        var addresses = LocalNetwork.Addresses();
        _address.Items.AddRange([Environment.MachineName, .. addresses]);
        _address.Text = installedUrl?.Host ?? Environment.MachineName;
        _port.Value = installedUrl?.Port ?? (server ? 7173 : 5080);
        _port.Enabled = _folder.Enabled = _browseFolder.Enabled = _existing is null;
        _folder.Text = Deployment.InstallFolder(Role);
        _instance.Items.Clear();
        _instance.Items.AddRange(Deployment.SqlInstances());
        _instance.Text = _instance.Items.Count > 0 ? _instance.Items[0]!.ToString() : "SQLEXPRESS";
        // A new Server on a PC without SQL: use SQL Server Express's installer when it was copied next to Setup.
        if (server && _existing is null && _instance.Items.Count == 0 && _sqlMedia.TextLength == 0 && SqlExpressNextToSetup() is { } sql)
            _sqlMedia.Text = sql;
        _install.Text = _existing is null ? "Install" : "Install update";
        _status.Text = _existing is not null
            ? LocalNetwork.IsCurrent(_existing.Url) ? $"Installed address  {_existing.Url}"
                : $"This PC no longer has the installed address {installedUrl!.Host}. Enter its current address or the computer name above and select Change address."
            : Deployment.HasUnfinishedInstall(Role)
                ? "An earlier installation on this PC did not finish. Check the settings and select Install to try again. Existing LabTrack data is kept."
                : "";
        _open.Visible = _certificate.Visible = !agent && _existing is not null;
        _export.Visible = server && _existing is not null;
        _exportStudent.Visible = master && _existing is not null;
        _pairingPassword.Clear();
        _adminPassword.Clear();
        _emergency.Clear();
        _emergencyConfirm.Clear();
        _netbirdKey.Clear();
        ShowNetBirdFields();
        if (agent) ShowStudentPc();
        KeepOrder();
    }

    // The NetBird option only appears when this Setup carries NetBird or NetBird is already on this PC.
    private void ShowNetBirdFields()
    {
        _netbird.Visible = Deployment.NetBirdAvailable;
        foreach (var control in _netbirdKeyFields) control.Visible = _netbird.Visible && _netbird.Checked;
    }

    /// <summary>
    /// Joins NetBird first when the option is ticked, so a wrong or expired key stops Setup before LabTrack is
    /// changed. Returns this PC's NetBird address, "" when it is connected but NetBird has not said its address
    /// yet, or null when the option is not used.
    /// </summary>
    private async Task<string?> ConnectNetBirdAsync(string? name, IProgress<string> progress)
    {
        if (!_netbird.Visible || !_netbird.Checked) return null;
        var key = _netbirdKey.Text;
        _netbirdKey.Clear();
        if (key.Trim().Length == 0)
        {
            if ((await NetBirdStatusAsync())?.OwnAddress is { } current) return current;
            throw new InvalidOperationException("Paste the NetBird setup key, or untick the NetBird option.");
        }
        var hostname = Deployment.NetBirdHostname(Role, name);
        return await Task.Run(() => Deployment.JoinNetBirdAsync(key, hostname, progress)) ?? "";
    }

    private static Task<LabSyncService.NetBirdStatus?> NetBirdStatusAsync() => Task.Run(() => LabSyncService.NetBirdPeers.StatusAsync());

    private static string NetBirdSummary(string? address, MachineRole role) => address switch
    {
        null => "",
        "" => Environment.NewLine + "NetBird is connected; its address will show in the NetBird console under Peers.",
        _ when role == MachineRole.Agent => Environment.NewLine + $"NetBird is connected ({address}). When the LAN doesn't reach the Server or Master PC, the PC Agent finds them through NetBird by itself.",
        _ => Environment.NewLine + $"NetBird is connected: other LabTrack PCs on NetBird reach this computer at {address}, and only they are let in through NetBird."
    };

    private static (string Instance, string Database)? ShowErrorsQuietly(Func<(string, string)> read)
    {
        try { return read(); } catch (Exception) { return null; }
    }

    private void ShowRestoreFields()
    {
        var visible = Role == MachineRole.Server && _existing is null && _restoreDatabase.Checked;
        foreach (var control in _restoreFields) control.Visible = visible;
        // A restored backup brings its own data.
        _demoData.Enabled = !_restoreDatabase.Checked;
        if (_restoreDatabase.Checked) _demoData.Checked = false;
        KeepOrder();
    }

    private async Task AddDemoDataAsync()
    {
        if (MessageBox.Show(this,
                "Add the LabTrack demo data to this Server's database?" + Environment.NewLine + Environment.NewLine
                + "It adds laboratories CL1–CL5 with 40 PCs each, sample faculty and student accounts (for example CUST-0001 / Custodian@123), "
                + "classes with a weekday timetable, and past attendance. Existing records are kept; demo records that already exist are not added twice. "
                + "LabTrack restarts and is offline for up to a few minutes.",
                "Add demo data", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        var progress = new Progress<string>(message => _status.Text = message);
        await Task.Run(() => Deployment.AddDemoDataAsync(progress));
        SelectRole();
        _status.Text = $"Demo data added. LabTrack is responding at {_existing!.Url}"
            + Environment.NewLine + "Sign in with the demo accounts, for example Custodian CUST-0001 / Custodian@123.";
    }

    private async Task RestoreInstalledAsync()
    {
        var (instance, database) = Deployment.InstalledDatabase();
        using var dialog = new OpenFileDialog { Filter = Deployment.BackupFilter, CheckFileExists = true, Title = "Choose the LabTrack database backup to restore" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (MessageBox.Show(this,
                $"Replace the database {database} with the data in{Environment.NewLine}{dialog.FileName}?{Environment.NewLine}{Environment.NewLine}"
                + "Everything now in LabTrack (accounts, classes, attendance) is replaced by the backup. A safety copy of the current database is saved first, "
                + "and it is put back automatically if the restore fails. LabTrack is offline for a minute while this runs.",
                "Restore database", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        var progress = new Progress<string>(message => _status.Text = message);
        var safety = await Task.Run(() => Deployment.RestoreServerDatabaseAsync(dialog.FileName, progress));
        SelectRole();
        _status.Text = $"Database restored on SQL Server {instance} and LabTrack is responding at {_existing!.Url}"
            + Environment.NewLine + "Sign in with the accounts from the backup."
            + Environment.NewLine + $"The previous database was saved as {safety}";
    }

    // Shows the installed Server's email settings, or empty fields for a new Server.
    private void FillEmail()
    {
        _installedEmail = _existing is null ? null : Deployment.ReadEmail();
        var email = _installedEmail;
        _emailEnabled.Checked = email is not null;
        _emailAddress.Text = email?.Address ?? "";
        _emailPassword.Clear();
        _emailFromName.Text = email?.FromName ?? EmailSettings.DefaultFromName;
        _emailDay.SelectedItem = email?.SendDay ?? "Monday";
        _emailHour.SelectedIndex = email?.SendHour is >= 0 and < 24 ? email.SendHour : 7;
        _emailCountFrom.Text = email?.CountMissedFrom ?? "";
        _emailPasswordHint.Text = email is not null ? "Leave the app password empty to keep the one already saved." : "";
        _emailEnabled.Text = _existing is null
            ? "Set up weekly email reminders to faculty (optional, can be done later)"
            : "Send weekly email reminders to faculty (uncheck and save to stop)";
        ShowEmailFields();
    }

    private void ShowEmailFields()
    {
        var server = Role == MachineRole.Server;
        foreach (var control in _emailFields) control.Visible = server && _emailEnabled.Checked;
        _emailPasswordHint.Visible = server && _emailEnabled.Checked && _emailPasswordHint.Text.Length > 0;
        _testEmail.Visible = server && _emailEnabled.Checked;
        // A new Server saves the settings with Install. An installed one saves them here, and saving
        // with the box unchecked removes them.
        _saveEmail.Visible = server && _existing is not null && (_emailEnabled.Checked || _installedEmail is not null);
        KeepOrder();
    }

    private EmailSettings ReadEmailFields()
    {
        var password = _emailPassword.TextLength > 0 ? _emailPassword.Text : _installedEmail?.AppPassword ?? "";
        return EmailSettings.Create(_emailAddress.Text, password, _emailFromName.Text, _emailDay.SelectedItem as string ?? "",
            Math.Max(0, _emailHour.SelectedIndex), _emailCountFrom.Text);
    }

    private async Task TestEmailAsync()
    {
        var email = ReadEmailFields();
        _status.Text = $"Sending a test email to {email.Address}…";
        await email.SendTestAsync();
        _status.Text = $"Test email sent to {email.Address}. Check that inbox (and its spam folder).";
    }

    private async Task SaveEmailAsync()
    {
        var progress = new Progress<string>(message => _status.Text = message);
        if (!_emailEnabled.Checked)
        {
            if (_installedEmail is null) { _status.Text = "Email reminders are not set up, so there is nothing to save."; return; }
            if (MessageBox.Show(this, "The email settings are removed from the Server and it stops sending reminder emails. The Server restarts, which takes a few seconds.",
                    "Remove email settings", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            await Task.Run(() => Deployment.RemoveEmailAsync(progress));
            SelectRole();
            _status.Text = "Email settings removed. The Server no longer sends reminder emails.";
            return;
        }
        var email = ReadEmailFields();
        await Task.Run(() => Deployment.SaveEmailAsync(email, progress));
        SelectRole();
        _status.Text = $"Email settings saved. Reminders are sent from {email.Address} on {email.SendDay}s at {_emailHour.Items[email.SendHour]} when automatic weekly emails are on (dashboard → Email Reminders).";
    }

    // Windows moves a field when it is shown for the first time, which put "Connect and load laboratories"
    // above the pairing file. The fields are put back in the order they were added.
    private void KeepOrder()
    {
        if (_content is null) return;
        _content.SuspendLayout();
        for (var index = 0; index < _order.Length; index++)
            if (_content.Controls.GetChildIndex(_order[index]) != index) _content.Controls.SetChildIndex(_order[index], index);
        _content.ResumeLayout();
    }

    // Shows the file and settings of the installed PC Agent, if any, until another file is chosen.
    private void ShowStudentPc()
    {
        var (file, settings) = Deployment.ReadStudentPc();
        _studentFile = null;
        _studentFilePath.Text = file is null ? "" : $"In use: laboratory {file.RoomCode}, exported {file.ExportedAtUtc.ToLocalTime():g}";
        FillPcNames(file, settings?.PcIdentifier);
        _lock.Checked = settings?.LockEnabled ?? true;
        if (_existing is not null)
            _status.Text = $"Installed. This PC is {settings?.PcIdentifier} in laboratory {file?.RoomCode}, using the Server at {_existing.Url}"
                + Environment.NewLine + "Select Install update to apply a new version, file, PC name, or emergency code. Leave the emergency code empty to keep the current one.";
    }

    private void FillPcNames(StudentPcFile? file, string? current)
    {
        _pcName.Items.Clear();
        if (file is null) { _pcName.Text = current ?? ""; return; }
        _pcName.Items.AddRange([.. file.Workstations]);
        _pcName.Text = file.Workstations.FirstOrDefault(w => w.Equals(current, StringComparison.OrdinalIgnoreCase))
            ?? file.Workstations.FirstOrDefault(w => w.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            ?? current ?? "";
    }

    private void ChooseStudentPcFile()
    {
        using var dialog = new OpenFileDialog { Filter = $"LabTrack student PC file (*{StudentPcFile.Extension})|*{StudentPcFile.Extension}", CheckFileExists = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var file = StudentPcFile.Open(dialog.FileName);
        _studentFile = file;
        _studentFilePath.Text = dialog.FileName;
        FillPcNames(file, _pcName.Text.Length > 0 ? _pcName.Text : null);
        _status.Text = $"Laboratory {file.RoomCode}: Server {file.ServerUrl}, Master PC {file.MasterUrl}. {file.Workstations.Count} workstation(s) listed.";
    }

    private async Task ExportStudentPcFileAsync()
    {
        _status.Text = "Reading the laboratory's workstations from the Server…";
        var file = await Deployment.CreateStudentPcFileAsync();
        using var dialog = new SaveFileDialog
        {
            Filter = $"LabTrack student PC file (*{StudentPcFile.Extension})|*{StudentPcFile.Extension}",
            FileName = $"LabTrack-{file.RoomCode}{StudentPcFile.Extension}"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) { _status.Text = ""; return; }
        file.Save(dialog.FileName);
        _status.Text = $"Student PC file saved for laboratory {file.RoomCode} with {file.Workstations.Count} workstation(s). "
            + "It holds no passwords or keys. Run Setup on each student PC and choose Student PC.";
    }

    private async Task InstallAgentAsync()
    {
        if (_existing is null && _studentFile is null) throw new InvalidOperationException("Choose the student PC file exported by this laboratory's Master PC.");
        if (_pcName.Text.Trim().Length == 0) throw new InvalidOperationException("Choose this PC's name.");
        if (_emergency.Text != _emergencyConfirm.Text) throw new InvalidOperationException("The two emergency codes don't match.");
        if (_emergency.TextLength is > 0 and < 6) throw new InvalidOperationException("Use an emergency code of at least 6 characters, or leave it empty.");
        var request = new AgentRequest(_studentFile, _pcName.Text, _emergency.TextLength > 0 ? _emergency.Text : null, _lock.Checked, _folder.Text);
        var first = _existing is null;
        var progress = new Progress<string>(message => _status.Text = message);
        string? netbird;
        try
        {
            netbird = await ConnectNetBirdAsync(_pcName.Text, progress);
            _existing = await Task.Run(() => Deployment.InstallAgentAsync(request, progress));
        }
        finally
        {
            _emergency.Clear();
            _emergencyConfirm.Clear();
        }
        var name = Deployment.ReadStudentPc().Settings?.PcIdentifier;
        SelectRole();
        _status.Text = (first ? "The PC Agent is installed." : "The PC Agent is updated.")
            + $" It starts at the next sign-in on this PC as {name}."
            + Environment.NewLine + "Sign out and sign in again to start it now. A PC Agent already running keeps its old settings until its user signs out."
            + NetBirdSummary(netbird, MachineRole.Agent);
    }

    private static void Browse(TextBox destination, string filter)
    {
        using var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true };
        if (dialog.ShowDialog() == DialogResult.OK) destination.Text = dialog.FileName;
    }

    private async Task LoadLabsAsync()
    {
        if (_pairingPath.TextLength == 0) throw new InvalidOperationException("Choose the Server pairing file first.");
        // Join NetBird first, so the Server can be reached from another network from this very first step.
        // The key box is then empty: Install sees this PC is already connected and keeps that connection.
        if (await ConnectNetBirdAsync(null, new Progress<string>(message => _status.Text = message)) is { } address)
            _status.Text = $"NetBird is connected{(address.Length > 0 ? $" ({address})" : "")}. Connecting to the Server…";
        _pairing = null;
        _lab.Items.Clear();
        var pairing = PairingFile.Open(_pairingPath.Text, _pairingPassword.Text);
        var labs = await Deployment.ReadLabsAsync(pairing);
        if (labs.Count == 0) throw new InvalidOperationException("Create an active laboratory on the Server dashboard, then load the list again.");
        _pairing = pairing;
        _lab.Items.AddRange([.. labs]);
        if (_lab.Items.Count == 1) _lab.SelectedIndex = 0;
        _status.Text = $"Connected to {pairing.ServerUrl}";
    }

    private async Task InstallAsync()
    {
        if (Role == MachineRole.Agent) { await InstallAgentAsync(); return; }
        if (_existing is null && Role == MachineRole.Master && (_pairing is null || _lab.SelectedItem is null))
            throw new InvalidOperationException("Connect using the pairing file and choose this computer’s laboratory.");
        var media = _sqlMedia.TextLength > 0 ? _sqlMedia.Text : null;
        if (_existing is null && Role == MachineRole.Server)
        {
            if (_adminPassword.TextLength < 12 || !_adminPassword.Text.Any(char.IsDigit) || !_adminPassword.Text.Any(char.IsLower))
                throw new InvalidOperationException("Enter an administrator password of at least 12 characters with a lowercase letter and a digit.");
            if (!Deployment.SqlInstances().Contains(_instance.Text.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                if (media is null)
                    throw new InvalidOperationException("SQL Server is not installed on this PC. Copy SQLEXPR_x64_ENU.exe next to LabTrackSetup.exe "
                        + "and open Setup again, or select Choose SQL Server Express installer.");
                if (!_terms.Checked)
                    throw new InvalidOperationException("SQL Server Express will be installed on this PC: tick \"I accept the Microsoft SQL Server license terms\".");
            }
        }
        var email = _existing is null && Role == MachineRole.Server && _emailEnabled.Checked ? ReadEmailFields() : null;
        var url = _existing?.Url ?? LocalNetwork.HttpsUrl(_address.Text, (int)_port.Value);
        var restoreFrom = _existing is null && Role == MachineRole.Server && _restoreDatabase.Checked ? _restoreFile.Text : null;
        if (restoreFrom is { Length: 0 }) throw new InvalidOperationException("Choose the backup file to restore.");
        var request = new InstallRequest(Role, url, _instance.Text.Trim(), _database.Text.Trim(), _adminPassword.Text,
            media, _lan.Checked, _trust.Checked, _pairing, _lab.SelectedItem as LabOption, _folder.Text, _newDatabase.Checked, email, restoreFrom,
            _existing is null && Role == MachineRole.Server && _demoData.Checked && restoreFrom is null);
        var reused = _existing is null && Role == MachineRole.Server && _reuseDatabase.Checked;
        var progress = new Progress<string>(message => _status.Text = message);
        var role = Role;
        var netbird = await ConnectNetBirdAsync((_lab.SelectedItem as LabOption)?.RoomCode, progress);
        try
        {
            _existing = await Task.Run(() => Deployment.InstallAsync(request, progress));
            if (netbird is not null) await Task.Run(() => Deployment.AllowNetBirdFirewallAsync(role, new Uri(_existing.Url).Port));
        }
        catch
        {
            // The settings stay on screen so they can be corrected for another attempt.
            _status.Text = _existing is null ? "The installation did not finish. Correct the settings and select Install again."
                : $"The update did not finish. Installed address  {_existing.Url}";
            throw;
        }
        finally
        {
            _adminPassword.Clear();
            _emailPassword.Clear();
        }
        SelectRole();
        var suffix = Role == MachineRole.Server ? "Export a pairing file for the Master PC." : "The Master PC is configured for attendance sync.";
        if (Role == MachineRole.Server)
            suffix += Environment.NewLine + (email is null ? "Email reminders are not set up. You can set them up here later."
                : $"Email reminders will be sent from {email.Address}. Turn on automatic weekly emails on the dashboard's Email Reminders page.");
        if (reused) suffix = "The existing database was reused: sign in with the administrator password it already had." + Environment.NewLine + suffix;
        if (restoreFrom is not null) suffix = "The database was restored from the backup file: sign in with the accounts it holds." + Environment.NewLine + suffix;
        if (request.DemoData) suffix = "Demo data was added: sign in with the demo accounts, for example Custodian CUST-0001 / Custodian@123." + Environment.NewLine + suffix;
        _status.Text = $"Installed and responding at {_existing!.Url}{Environment.NewLine}{suffix}{NetBirdSummary(netbird, role)}";
    }

    private async Task ChangeAddressAsync()
    {
        var role = Role;
        var before = _existing!;
        var host = _address.Text;
        var progress = new Progress<string>(message => _status.Text = message);
        var next = await Task.Run(() => Deployment.ChangeAddressAsync(role, host, progress));
        SelectRole();
        var certificate = next.CertificateSha256 == before.CertificateSha256
            ? "The certificate did not change."
            : "The certificate changed: export the public certificate again for the other PCs.";
        var followUp = role == MachineRole.Server
            ? "Export a new pairing file and pair each Master PC again."
            : "Update the Master PC address on this laboratory's student PCs.";
        _status.Text = $"LabTrack now uses {next.Url}{Environment.NewLine}{certificate}{Environment.NewLine}{followUp}";
    }

    private async Task RepairAsync()
    {
        if (_pairingPath.TextLength == 0) throw new InvalidOperationException("Choose the new pairing file exported by the Server first.");
        var pairing = PairingFile.Open(_pairingPath.Text, _pairingPassword.Text);
        var progress = new Progress<string>(message => _status.Text = message);
        var netbird = await ConnectNetBirdAsync(null, progress);
        var installed = await Task.Run(() => Deployment.RepairAsync(pairing, progress));
        if (netbird is not null) await Task.Run(() => Deployment.AllowNetBirdFirewallAsync(MachineRole.Master, new Uri(installed.Url).Port));
        _pairingPassword.Clear();
        _status.Text = $"Paired with {pairing.ServerUrl} and a new snapshot was received.{NetBirdSummary(netbird, MachineRole.Master)}";
    }

    private async Task UninstallAsync()
    {
        if (Role == MachineRole.Agent)
        {
            if (MessageBox.Show(this, "The PC Agent, its settings, its start at sign-in, and the LabTrack certificates this PC trusts are removed. "
                    + "A PC Agent that is running now is closed, so anyone signed in is no longer locked.",
                    "Uninstall LabTrack PC Agent", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            await Task.Run(() => Deployment.UninstallAgentAsync(new Progress<string>(message => _status.Text = message)));
            SelectRole();
            _status.Text = "The LabTrack PC Agent was removed from this PC.";
            return;
        }
        var role = Role;
        var server = role == MachineRole.Server;
        var name = server ? "Server" : "Master PC";
        var queued = Deployment.QueuedAttendance(role);
        bool removeData;
        using (var prompt = new Form
        {
            Text = $"Uninstall LabTrack {name}", StartPosition = FormStartPosition.CenterParent, Font = Font,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12)
        })
        {
            var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true };
            var explanation = "The Windows service, program files, settings, certificate, and firewall rule are removed from this PC."
                + (server ? " The SQL database and its records are not deleted." : "");
            layout.Controls.Add(new Label { Text = explanation, AutoSize = true, MaximumSize = new Size(430, 0), Margin = new Padding(3, 3, 3, 10) });
            var data = new CheckBox
            {
                AutoSize = true, MaximumSize = new Size(430, 0),
                Text = server ? "Also delete uploaded attachments and report templates"
                    : "Also delete the offline snapshot and queued attendance"
            };
            layout.Controls.Add(data);
            if (queued > 0)
                layout.Controls.Add(new Label
                {
                    Text = $"{queued} attendance record(s) on this Master PC have not been sent to the Server yet.",
                    AutoSize = true, MaximumSize = new Size(430, 0), ForeColor = Maroon
                });
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 12, 0, 0) };
            var proceed = ActionButton("Uninstall");
            proceed.DialogResult = DialogResult.OK;
            var cancel = ActionButton("Cancel");
            cancel.DialogResult = DialogResult.Cancel;
            buttons.Controls.AddRange([proceed, cancel]);
            layout.Controls.Add(buttons);
            prompt.Controls.Add(layout);
            prompt.CancelButton = cancel;
            if (prompt.ShowDialog(this) != DialogResult.OK) return;
            removeData = data.Checked;
        }

        var progress = new Progress<string>(message => _status.Text = message);
        await Task.Run(() => Deployment.UninstallAsync(role, removeData, progress));
        SelectRole();
        _status.Text = $"LabTrack {name} was removed from this PC."
            + (removeData ? "" : " Its data folder was kept and is used again if you install to the same folder.")
            + (server ? " The SQL database was not deleted." : "");
    }

    private void ExportPairing()
    {
        var pairing = Deployment.ReadPairing();
        using var passwordPrompt = new Form
        {
            Text = "Protect the pairing file", ClientSize = new Size(380, 118),
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false
        };
        var label = new Label { Text = "Choose a password of at least 12 characters.", AutoSize = true, Location = new Point(12, 13) };
        var password = PasswordBox();
        password.SetBounds(12, 39, 355, 24);
        var proceed = ActionButton("Continue");
        proceed.DialogResult = DialogResult.OK;
        proceed.SetBounds(12, 75, 86, 27);
        passwordPrompt.Controls.AddRange([label, password, proceed]);
        passwordPrompt.AcceptButton = proceed;
        if (passwordPrompt.ShowDialog(this) != DialogResult.OK) return;
        if (password.TextLength < 12) throw new InvalidOperationException("Use a pairing password with at least 12 characters.");
        using var dialog = new SaveFileDialog { Filter = "LabTrack pairing file (*.labtrackpair)|*.labtrackpair", FileName = "LabTrack-Server.labtrackpair" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            PairingFile.Save(dialog.FileName, pairing, password.Text);
            _status.Text = "Pairing file saved. Give its password to the Master PC operator separately.";
        }
    }

    private void ExportCertificate()
    {
        using var dialog = new SaveFileDialog { Filter = "Public certificate (*.cer)|*.cer", FileName = $"LabTrack-{Role}.cer" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            File.Copy(Deployment.CertificatePath(Role), dialog.FileName, overwrite: true);
            _status.Text = "Public certificate saved for LabTrack clients.";
        }
    }

    private async Task DoAsync(Func<Task> action)
    {
        _busy = true;
        _role.Enabled = _install.Enabled = _loadLabs.Enabled = _export.Enabled = _certificate.Enabled = _open.Enabled = _browseFolder.Enabled = _changeAddress.Enabled = _repair.Enabled = _uninstall.Enabled = _exportStudent.Enabled = false;
        try { await action(); }
        catch (HttpRequestException)
        {
            ShowError("LabTrack could not reach the Server. Check that the Server is running, and that both PCs are on the same network, "
                + "or both connected to NetBird (tick the NetBird option and paste the setup key; both PCs need internet).");
        }
        catch (Exception error) { ShowError(error.Message); }
        finally
        {
            _busy = false;
            _role.Enabled = _install.Enabled = _loadLabs.Enabled = _export.Enabled = _certificate.Enabled = _open.Enabled = _changeAddress.Enabled = _repair.Enabled = _uninstall.Enabled = _exportStudent.Enabled = true;
            _browseFolder.Enabled = _existing is null;
        }
    }

    private void ShowErrors(Action action)
    {
        try { action(); }
        catch (Exception error) { ShowError(error.Message); }
    }

    private void ShowError(string message) => MessageBox.Show(this, message, "LabTrack Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
}
