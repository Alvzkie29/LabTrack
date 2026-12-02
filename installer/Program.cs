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
    private readonly CheckBox _lock = new() { Text = "Lock this PC until a student signs in (turn off only for testing)", Checked = true, AutoSize = true };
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
        AddField(content, "Initial password for admin@labtrack.local", _adminPassword, _serverControls);
        var browseSql = ActionButton("Choose SQL Server Express setup.exe…");
        browseSql.Click += (_, _) => Browse(_sqlMedia, "SQL Server setup (setup.exe)|setup.exe");
        AddField(content, "SQL Server Express media for a PC without SQL", _sqlMedia, _serverControls);
        Add(content, browseSql, _serverControls);
        Add(content, _terms, _serverControls);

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
        if (agent) ShowStudentPc();
        KeepOrder();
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
        try
        {
            var progress = new Progress<string>(message => _status.Text = message);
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
            + Environment.NewLine + "Sign out and sign in again to start it now. A PC Agent already running keeps its old settings until its user signs out.";
    }

    private static void Browse(TextBox destination, string filter)
    {
        using var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true };
        if (dialog.ShowDialog() == DialogResult.OK) destination.Text = dialog.FileName;
    }

    private async Task LoadLabsAsync()
    {
        if (_pairingPath.TextLength == 0) throw new InvalidOperationException("Choose the Server pairing file first.");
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
            if (!Deployment.SqlInstances().Contains(_instance.Text.Trim(), StringComparer.OrdinalIgnoreCase)
                && (media is null || !_terms.Checked))
                throw new InvalidOperationException("Choose the SQL Server Express media and accept the Microsoft license terms.");
        }
        var url = _existing?.Url ?? LocalNetwork.HttpsUrl(_address.Text, (int)_port.Value);
        var request = new InstallRequest(Role, url, _instance.Text.Trim(), _database.Text.Trim(), _adminPassword.Text,
            media, _lan.Checked, _trust.Checked, _pairing, _lab.SelectedItem as LabOption, _folder.Text, _newDatabase.Checked);
        var reused = _existing is null && Role == MachineRole.Server && !request.NewDatabase;
        try
        {
            var progress = new Progress<string>(message => _status.Text = message);
            _existing = await Task.Run(() => Deployment.InstallAsync(request, progress));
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
        }
        SelectRole();
        var suffix = Role == MachineRole.Server ? "Export a pairing file for the Master PC." : "The Master PC is configured for attendance sync.";
        if (reused) suffix = "The existing database was reused: sign in with the administrator password it already had." + Environment.NewLine + suffix;
        _status.Text = $"Installed and responding at {_existing!.Url}{Environment.NewLine}{suffix}";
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
        await Task.Run(() => Deployment.RepairAsync(pairing, progress));
        _pairingPassword.Clear();
        _status.Text = $"Paired with {pairing.ServerUrl} and a new snapshot was received.";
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
            ShowError("LabTrack could not connect using these server settings. Check that both PCs are on the lab network and the Server is running.");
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
