using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using MedicalTrading.Application.Backup;
using MySql.Data.MySqlClient;

namespace MedicalTrading.Infrastructure.Backup;

/// <summary>The MySQL command-line tools on the Main Computer.</summary>
internal sealed record MySqlTools(string MySqlDump, string MySql)
{
    public static MySqlTools Locate(string? configuredBinDirectory)
    {
        IEnumerable<string> candidates = !string.IsNullOrWhiteSpace(configuredBinDirectory)
            ? [configuredBinDirectory]
            : FindInstalledBinDirectories();

        foreach (var bin in candidates)
        {
            var tools = new MySqlTools(Path.Combine(bin, "mysqldump.exe"), Path.Combine(bin, "mysql.exe"));
            if (File.Exists(tools.MySqlDump) && File.Exists(tools.MySql))
                return tools;
        }
        throw new BackupException(
            "The MySQL tools (mysqldump.exe and mysql.exe) were not found on the Main Computer. " +
            "Set \"Backup:MySqlBinDirectory\" in the API settings to the MySQL Server bin folder.");
    }

    /// <summary>Program Files\MySQL\MySQL Server x.y\bin, newest version first (as deploy/common.ps1 does).</summary>
    private static IEnumerable<string> FindInstalledBinDirectories()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MySQL");
        if (!Directory.Exists(root)) return [];
        return new DirectoryInfo(root).EnumerateDirectories("MySQL Server *")
            .Select(d => (dir: d, ok: Version.TryParse(d.Name["MySQL Server ".Length..], out var v), version: v))
            .Where(d => d.ok)
            .OrderByDescending(d => d.version)
            .Select(d => Path.Combine(d.dir.FullName, "bin"));
    }
}

/// <summary>
/// A temporary MySQL option file holding the database account, so the password never appears on a command line.
/// Readable only by the service account, SYSTEM and Administrators; deleted after use.
/// </summary>
internal sealed class MySqlCredentialsFile : IDisposable
{
    private MySqlCredentialsFile(string path) => FilePath = path;

    public string FilePath { get; }

    public static MySqlCredentialsFile Create(string directory, MySqlConnectionStringBuilder connection)
    {
        var folder = Directory.CreateDirectory(Path.Combine(directory, "tmp")).FullName;
        var path = Path.Combine(folder, $"{Guid.NewGuid():N}.cnf");
        var password = connection.Password.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        var content = Encoding.UTF8.GetBytes(
            "[client]\n" +
            $"user={connection.UserID}\n" +
            $"password=\"{password}\"\n" +
            $"host={connection.Server}\n" +
            $"port={connection.Port.ToString(CultureInfo.InvariantCulture)}\n");

        if (OperatingSystem.IsWindows())
        {
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (var sid in new[]
                     {
                         WindowsIdentity.GetCurrent().User!,
                         new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                         new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                     })
                security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
            using var stream = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096,
                FileOptions.None, security);
            stream.Write(content);
        }
        else
        {
            using var stream = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
            stream.Write(content);
        }
        return new MySqlCredentialsFile(path);
    }

    public void Dispose()
    {
        try { File.Delete(FilePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* removed on the next run */ }
    }
}

/// <summary>Runs a command-line tool, streaming its standard input/output (backups can be large).</summary>
internal static class ProcessRunner
{
    public static async Task<(int ExitCode, string Errors)> RunAsync(
        string executable, IEnumerable<string> arguments, Stream? input, Stream? output, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardInput = input is not null,
            RedirectStandardOutput = output is not null,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new BackupException($"Could not start {Path.GetFileName(executable)}.");
        await using var kill = cancellationToken.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* already exited */ }
        });

        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var copyOut = output is null ? Task.CompletedTask : process.StandardOutput.BaseStream.CopyToAsync(output, CancellationToken.None);
        var copyIn = input is null ? Task.CompletedTask : FeedAsync(process, input);

        await Task.WhenAll(copyIn, copyOut);
        await process.WaitForExitAsync(CancellationToken.None);
        var errorText = await errors;
        cancellationToken.ThrowIfCancellationRequested();
        return (process.ExitCode, errorText);
    }

    private static async Task FeedAsync(Process process, Stream input)
    {
        try
        {
            await input.CopyToAsync(process.StandardInput.BaseStream);
        }
        catch (IOException)
        {
            // The tool stopped reading (it failed): its exit code and error output say why.
        }
        finally
        {
            try { process.StandardInput.Close(); }
            catch (IOException) { /* already closed */ }
        }
    }
}
