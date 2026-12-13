using System.Data;
using System.ServiceProcess;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

namespace LabTrack.Setup;

// Restoring a LabTrack database from a SQL Server backup file (.bak), so nobody needs sqlcmd:
// on a new Server install ("Restore from a backup file") and on an installed Server ("Restore database…").
internal static partial class Deployment
{
    public const string BackupFilter = "SQL Server backup (*.bak)|*.bak";
    private const int RestoreTimeoutSeconds = 900;

    /// <summary>The SQL instance and database the installed Server uses, from its settings file.</summary>
    public static (string Instance, string Database) InstalledDatabase()
    {
        var config = JsonNode.Parse(File.ReadAllText(Path.Combine(Root(MachineRole.Server), ConfigFile)));
        var connection = config?["ConnectionStrings"]?["DefaultConnection"]?.GetValue<string>()
            ?? throw new InvalidOperationException("The installed Server has no database connection in its settings.");
        var builder = new SqlConnectionStringBuilder(connection);
        var source = builder.DataSource.Replace("lpc:", "", StringComparison.OrdinalIgnoreCase);
        var slash = source.IndexOf('\\');
        return (slash < 0 ? "MSSQLSERVER" : source[(slash + 1)..], builder.InitialCatalog);
    }

    /// <summary>
    /// Replaces the installed Server's database with the one in <paramref name="backupFile"/>. A safety copy of the
    /// current database is saved first; if the restore fails or LabTrack does not start on the restored data,
    /// the safety copy is put back. Returns the path of the safety copy.
    /// </summary>
    public static async Task<string> RestoreServerDatabaseAsync(string backupFile, IProgress<string> progress)
    {
        var current = ReadInstallation(MachineRole.Server) ?? throw new InvalidOperationException("Install the Server first.");
        var (instance, database) = InstalledDatabase();

        progress.Report("Checking the backup file…");
        await using var staged = await StageBackupAsync(instance, backupFile);

        progress.Report($"Saving a safety copy of the current database {database}…");
        var safety = await BackupDatabaseAsync(instance, database);

        try
        {
            progress.Report("Stopping the LabTrack service…");
            await StopServiceAsync(MachineRole.Server);
            progress.Report("Restoring the database (this can take a minute)…");
            await RestoreAsync(instance, database, staged.Path);
            progress.Report("Starting LabTrack on the restored database…");
            using (var controller = new ServiceController(ServiceName(MachineRole.Server))) controller.Start();
            await WaitForAppAsync(current, MachineRole.Server, HealthCheck.Update);
            return safety;
        }
        catch (Exception error)
        {
            progress.Report("Putting the previous database back…");
            string outcome;
            try
            {
                await StopServiceAsync(MachineRole.Server);
                await RestoreAsync(instance, database, safety);
                using (var controller = new ServiceController(ServiceName(MachineRole.Server))) controller.Start();
                await WaitForAppAsync(current, MachineRole.Server, HealthCheck.Rollback);
                outcome = "Nothing was changed: the previous database was put back and LabTrack is running again.";
            }
            catch (Exception rollbackError)
            {
                outcome = $"The previous database could not be put back automatically ({rollbackError.Message}). "
                    + $"Its safety copy is kept at {safety}.";
            }
            throw new InvalidOperationException(error.Message + Environment.NewLine + Environment.NewLine + outcome, error);
        }
    }

    /// <summary>
    /// Fills the installed Server's database with the capstone demo data (labs CL1-CL5, accounts, classes, past
    /// attendance). The Server restarts once with the demo-data switch on; the switch is then removed again, so
    /// later restarts don't add demo records back. Existing records are kept.
    /// </summary>
    public static async Task AddDemoDataAsync(IProgress<string> progress)
    {
        await ReconfigureAsync(MachineRole.Server, progress, HealthCheck.Update, (current, settings) =>
        {
            settings["DemoData"] = new JsonObject { ["Seed"] = true };
            return current;
        });
        var config = Path.Combine(Root(MachineRole.Server), ConfigFile);
        var saved = JsonNode.Parse(File.ReadAllText(config))!.AsObject();
        if (saved.Remove("DemoData")) WriteJson(config, saved);
    }

    /// <summary>Restores a backup into a database that does not exist yet (a new Server install).</summary>
    private static async Task RestoreNewDatabaseAsync(InstallRequest request)
    {
        await using var staged = await StageBackupAsync(request.Instance, request.RestoreFrom!);
        try { await RestoreAsync(request.Instance, request.Database, staged.Path); }
        catch
        {
            // Leave nothing behind, so the same name can be used for the next attempt.
            try
            {
                SqlConnection.ClearAllPools();
                await using var connection = await OpenMasterAsync(request.Instance);
                await using var drop = new SqlCommand($"""
                    IF DB_ID(@name) IS NOT NULL
                    BEGIN
                        ALTER DATABASE [{request.Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        DROP DATABASE [{request.Database}];
                    END
                    """, connection);
                drop.Parameters.AddWithValue("@name", request.Database);
                await drop.ExecuteNonQueryAsync();
            }
            catch (SqlException) { }
            throw;
        }
    }

    // SQL Server reads the file with its own service account, which usually can't open a user's Desktop or
    // Downloads. Setup runs as administrator, so it copies the file into the instance's own backup folder.
    private static async Task<StagedBackup> StageBackupAsync(string instance, string backupFile)
    {
        if (!File.Exists(backupFile)) throw new InvalidOperationException("The backup file was not found: " + backupFile);
        await using var connection = await OpenMasterAsync(instance);
        var folder = await ScalarAsync(connection, "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(400))");
        Directory.CreateDirectory(folder);
        var staged = new StagedBackup(Path.Combine(folder, $"LabTrack-restore-{Guid.NewGuid():N}.bak"));
        File.Copy(backupFile, staged.Path);
        try
        {
            await using var header = new SqlCommand("RESTORE HEADERONLY FROM DISK = @path", connection) { CommandTimeout = RestoreTimeoutSeconds };
            header.Parameters.AddWithValue("@path", staged.Path);
            await using var reader = await header.ExecuteReaderAsync();
            if (!await reader.ReadAsync()) throw new InvalidOperationException("The file holds no database backup.");
            if (Convert.ToInt32(reader["BackupType"]) != 1)
                throw new InvalidOperationException("Choose a full database backup. This file holds a partial (differential or log) backup.");
        }
        catch (SqlException error)
        {
            await staged.DisposeAsync();
            throw new InvalidOperationException(error.Number == 3169 || error.Message.Contains("version", StringComparison.OrdinalIgnoreCase)
                ? "This backup was made on a newer SQL Server version than the one on this PC. Install the same or a newer SQL Server Express, then try again."
                : "This file is not a SQL Server database backup that this PC can read." + Environment.NewLine + error.Message, error);
        }
        catch
        {
            await staged.DisposeAsync();
            throw;
        }
        return staged;
    }

    private static async Task RestoreAsync(string instance, string database, string backupPath)
    {
        SqlConnection.ClearAllPools();
        await using var connection = await OpenMasterAsync(instance);
        var dataFolder = await ScalarAsync(connection, "SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(400))");
        var logFolder = await ScalarAsync(connection, "SELECT CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS nvarchar(400))");

        // Each file in the backup is moved into this instance's data folders under this database's name.
        var files = new List<(string Logical, string Physical)>();
        await using (var list = new SqlCommand("RESTORE FILELISTONLY FROM DISK = @path", connection) { CommandTimeout = RestoreTimeoutSeconds })
        {
            list.Parameters.AddWithValue("@path", backupPath);
            await using var reader = await list.ExecuteReaderAsync();
            int data = 0, logs = 0;
            while (await reader.ReadAsync())
            {
                var logical = (string)reader["LogicalName"];
                string name;
                if (((string)reader["Type"]).Equals("L", StringComparison.OrdinalIgnoreCase))
                    name = logs++ == 0 ? $"{database}_log.ldf" : $"{database}_log_{logs - 1}.ldf";
                else
                    name = data++ == 0 ? $"{database}.mdf" : $"{database}_{data - 1}.ndf";
                files.Add((logical, Path.Combine(name.EndsWith(".ldf") ? logFolder : dataFolder, name)));
            }
        }

        var moves = string.Join(", ", files.Select((_, i) => $"MOVE @logical{i} TO @physical{i}"));
        await using var restore = new SqlCommand($"""
            IF DB_ID(@name) IS NOT NULL ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
            RESTORE DATABASE [{database}] FROM DISK = @path WITH REPLACE, RECOVERY, {moves};
            ALTER DATABASE [{database}] SET MULTI_USER;
            DECLARE @owner nvarchar(max) = N'ALTER AUTHORIZATION ON DATABASE::[{database}] TO ' + QUOTENAME(SUSER_SNAME(0x01));
            EXEC(@owner);
            """, connection) { CommandTimeout = RestoreTimeoutSeconds };
        restore.Parameters.AddWithValue("@name", database);
        restore.Parameters.AddWithValue("@path", backupPath);
        for (var i = 0; i < files.Count; i++)
        {
            restore.Parameters.AddWithValue($"@logical{i}", files[i].Logical);
            restore.Parameters.AddWithValue($"@physical{i}", files[i].Physical);
        }
        await restore.ExecuteNonQueryAsync();

        connection.ChangeDatabase(database);
        var tables = await ScalarAsync(connection, "SELECT CAST(COUNT(*) AS nvarchar(10)) FROM sys.tables WHERE name IN (N'AspNetUsers', N'Laboratories', N'__EFMigrationsHistory')");
        if (tables != "3") throw new InvalidOperationException("The backup restored, but it is not a LabTrack database (it has no LabTrack accounts or laboratories).");
        await GrantServiceAccessAsync(connection);
    }

    /// <summary>Saves a copy-only backup of the database into the instance's backup folder and returns its path.</summary>
    private static async Task<string> BackupDatabaseAsync(string instance, string database)
    {
        await using var connection = await OpenMasterAsync(instance);
        var folder = await ScalarAsync(connection, "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(400))");
        var path = Path.Combine(folder, $"{database}-before-restore-{DateTime.Now:yyyyMMdd-HHmmss}.bak");
        await using var backup = new SqlCommand($"BACKUP DATABASE [{database}] TO DISK = @path WITH COPY_ONLY, INIT", connection)
            { CommandTimeout = RestoreTimeoutSeconds };
        backup.Parameters.AddWithValue("@path", path);
        await backup.ExecuteNonQueryAsync();
        return path;
    }

    // The Server runs as NETWORK SERVICE; it owns the LabTrack database.
    private static async Task GrantServiceAccessAsync(SqlConnection connection)
    {
        var identity = IdentityName(MachineRole.Server);
        await using var grant = new SqlCommand($"""
            DECLARE @login nvarchar(max) = N'CREATE LOGIN ' + QUOTENAME(@identity) + N' FROM WINDOWS';
            IF SUSER_ID(@identity) IS NULL EXEC(@login);
            IF DATABASE_PRINCIPAL_ID(@identity) IS NULL CREATE USER [{identity}] FOR LOGIN [{identity}];
            IF IS_ROLEMEMBER(N'db_owner', @identity) <> 1 ALTER ROLE [db_owner] ADD MEMBER [{identity}];
            """, connection);
        grant.Parameters.AddWithValue("@identity", identity);
        await grant.ExecuteNonQueryAsync();
    }

    private static async Task<SqlConnection> OpenMasterAsync(string instance)
    {
        var connection = new SqlConnection(SqlConnectionString(instance, "master"));
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<string> ScalarAsync(SqlConnection connection, string query)
    {
        await using var command = new SqlCommand(query, connection);
        return (await command.ExecuteScalarAsync())?.ToString()?.Trim() ?? "";
    }

    // The staged copy is deleted when it is no longer needed.
    private sealed record StagedBackup(string Path) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            try { File.Delete(Path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return ValueTask.CompletedTask;
        }
    }
}
