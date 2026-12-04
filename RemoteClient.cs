using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FileCommander;

/// <summary>Saved connection settings for the remote window.</summary>
public sealed class RemoteProfile
{
    public string Protocol { get; set; } = "SFTP";      // "SFTP" or "SCP"
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string User { get; set; } = "";
    public string KeyFile { get; set; } = "";
    public string RemotePath { get; set; } = ".";

    /// <summary>Password login is used (the password is asked for each connection and never saved).</summary>
    public bool PasswordLogin { get; set; }

    /// <summary>The password for this session. Kept in memory only, never written to settings.</summary>
    [JsonIgnore]
    public string Password { get; set; }

    [JsonIgnore]
    public bool IsScp => string.Equals(Protocol, "SCP", StringComparison.OrdinalIgnoreCase);
}

public sealed class RemoteEntry
{
    public string Name = "";
    public bool IsDir;
    public bool IsLink;
    public long Size;
    public DateTime Modified;
}

public sealed class RemoteException : Exception
{
    public RemoteException(string message) : base(message) { }
}

/// <summary>
/// SFTP and SCP through the OpenSSH client that ships with Windows (ssh, sftp, scp).
/// Listing, folder actions and delete always use SFTP; transfers use SCP when the SCP protocol is selected.
/// Key-file, ssh-agent and password logins work; a password is handed over through SSH_ASKPASS and is never saved.
/// Host keys are checked strictly (StrictHostKeyChecking=yes): an unknown host is refused until it was connected once with ssh.
/// </summary>
public static class RemoteClient
{
    /// <summary>Environment variable that carries the password to the askpass helper mode of the app.</summary>
    public const string AskpassVariable = "FC_ASKPASS_SECRET";

    static readonly Regex ListLine = new(
        // permission columns may be masked by sftp when it runs under the app ("dr-x******"): the type letter and the name are what matters
        @"^([-dlcbps][-rwxsStT*]{9})\s+(?:\d+|\?)\s+\S+\s+\S+\s+(\d+)\s+([A-Za-z]{3}\s+\d{1,2}\s+(?:\d{4}|\d{1,2}:\d{2}))\s+(.+)$",
        RegexOptions.Compiled);

    /// <summary>Parses the output of "ls -la" from sftp. Folders first, then by name.</summary>
    public static List<RemoteEntry> ParseListing(string output)
    {
        var list = new List<RemoteEntry>();
        foreach (var raw in output.Split('\n'))
        {
            var m = ListLine.Match(raw.TrimEnd('\r'));
            if (!m.Success) continue;
            string name = m.Groups[4].Value;
            if (name.Contains(" -> ", StringComparison.Ordinal)) name = name[..name.IndexOf(" -> ", StringComparison.Ordinal)];
            int slash = name.LastIndexOf('/');   // sftp prints the path argument before the name: "./.profile"
            if (slash >= 0) name = name[(slash + 1)..];
            if (name == "." || name == "..") continue;
            char type = m.Groups[1].Value[0];
            bool link = type == 'l';
            if (link)
            {
                int arrow = name.IndexOf(" -> ", StringComparison.Ordinal);
                if (arrow >= 0) name = name[..arrow];
            }
            list.Add(new RemoteEntry
            {
                Name = name,
                IsDir = type == 'd',
                IsLink = link,
                Size = long.TryParse(m.Groups[2].Value, out var size) ? size : 0,
                Modified = ParseDate(m.Groups[3].Value)
            });
        }
        list.Sort((a, b) => a.IsDir != b.IsDir ? (a.IsDir ? -1 : 1)
            : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    static DateTime ParseDate(string s)
    {
        s = Regex.Replace(s, @"\s+", " ");   // "Nov 29  2024" has two spaces
        if (!DateTime.TryParseExact(s, new[] { "MMM d HH:mm", "MMM d yyyy" }, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var d))
            return default;
        if (d.Year == 1)   // no year in the listing: the current year, or the last one if that is in the future
        {
            d = new DateTime(DateTime.Now.Year, d.Month, d.Day, d.Hour, d.Minute, 0);
            if (d > DateTime.Now.AddDays(1)) d = d.AddYears(-1);
        }
        return d;
    }

    /// <summary>Runs one command on the server over ssh (used for read-only commands such as du).</summary>
    public static async Task<(int Code, string Out, string Err)> ExecAsync(RemoteProfile p, string command, CancellationToken ct)
    {
        var args = BaseArgs(p);
        int port = args.IndexOf("-P");
        if (port >= 0) args[port] = "-p";   // ssh uses -p for the port, sftp and scp use -P
        args.Add(Target(p));
        args.Add(command);
        return await RunAsync("ssh", args, null, ct, p);
    }

    public static string LastLineOf(string err, string fallback) => LastLine(err, fallback);

    public static async Task<List<RemoteEntry>> ListAsync(RemoteProfile p, string path, CancellationToken ct)
    {
        string output = await SftpAsync(p, $"ls -la {Q(path)}\n", ct);
        return ParseListing(output);
    }

    /// <summary>Downloads remote items into <paramref name="localDir"/>. Existing local files with the same name are overwritten.</summary>
    public static async Task DownloadAsync(RemoteProfile p, IList<(string Remote, bool IsDir, string Name)> items,
        string localDir, CancellationToken ct)
    {
        var viaSftp = new List<(string Remote, bool IsDir, string Name)>();
        foreach (var it in items)
        {
            if (UseScp(p, it.Remote)) await ScpAsync(p, new[] { "-r", Target(p) + ":" + ScpRemote(it.Remote), localDir }, ct);
            else viaSftp.Add(it);
        }
        if (viaSftp.Count == 0) return;
        var sb = new StringBuilder();
        // a folder goes into its parent with a trailing slash: sftp would otherwise nest it again when the folder exists
        foreach (var it in viaSftp)
            sb.Append(it.IsDir ? "get -r " : "get ").Append(Q(it.Remote)).Append(' ')
              .Append(it.IsDir ? QLocal(localDir.EndsWith('\\') || localDir.EndsWith('/') ? localDir : localDir + "\\")
                               : QLocal(Path.Combine(localDir, it.Name))).Append('\n');
        await SftpAsync(p, sb.ToString(), ct);
    }

    /// <summary>
    /// SCP mode uses scp, except for remote paths with a space: scp on Windows cannot transfer to or from
    /// such a path (any quoting fails), so those transfers use sftp, which handles them.
    /// </summary>
    static bool UseScp(RemoteProfile p, string remotePath) => p.IsScp && !remotePath.Contains(' ');

    public static async Task UploadAsync(RemoteProfile p, IList<string> localPaths, string remoteDir, CancellationToken ct)
    {
        var viaSftp = new List<string>();
        foreach (var lp in localPaths)
        {
            string remote = RemoteJoin(remoteDir, Path.GetFileName(lp));
            if (UseScp(p, remote)) await ScpAsync(p, new[] { "-r", lp, Target(p) + ":" + ScpRemote(remote) }, ct);
            else viaSftp.Add(lp);
        }
        if (viaSftp.Count == 0) return;
        var sb = new StringBuilder();
        foreach (var lp in viaSftp)
        {
            // a folder goes into the remote parent (trailing slash): put would otherwise nest it when the folder exists
            if (Directory.Exists(lp))
                sb.Append("put -r ").Append(QLocal(lp)).Append(' ').Append(Q(remoteDir.EndsWith('/') ? remoteDir : remoteDir + "/")).Append('\n');
            else
                sb.Append("put ").Append(QLocal(lp)).Append(' ').Append(Q(RemoteJoin(remoteDir, Path.GetFileName(lp)))).Append('\n');
        }
        await SftpAsync(p, sb.ToString(), ct);
    }

    public static Task MkdirAsync(RemoteProfile p, string path, CancellationToken ct) =>
        SftpAsync(p, $"mkdir {Q(path)}\n", ct);

    public static Task RenameAsync(RemoteProfile p, string from, string to, CancellationToken ct) =>
        SftpAsync(p, $"rename {Q(from)} {Q(to)}\n", ct);

    /// <summary>Deletes a file, or an empty folder (SFTP has no recursive delete).</summary>
    public static Task DeleteAsync(RemoteProfile p, string path, bool isDir, CancellationToken ct) =>
        SftpAsync(p, (isDir ? "rmdir " : "rm ") + Q(path) + "\n", ct);

    public static string RemoteJoin(string dir, string name)
    {
        if (dir.EndsWith('/')) return dir + name;
        return dir + "/" + name;
    }

    public static string RemoteParent(string path)
    {
        string p = path.TrimEnd('/');
        if (p.Length == 0) return "/";
        if (p == "/") return "/";
        if (p == ".") return "..";
        if (p == "..") return "../..";
        int i = p.LastIndexOf('/');
        if (i < 0) return ".";
        return i == 0 ? "/" : p[..i];
    }

    // ---------------------------------------------------------------------

    static List<string> BaseArgs(RemoteProfile p)
    {
        var a = new List<string>
        {
            "-o", "StrictHostKeyChecking=yes",
            "-o", "ConnectTimeout=20",
            "-P", p.Port.ToString(CultureInfo.InvariantCulture)
        };
        if (p.PasswordLogin)
        {
            // password is handed over through SSH_ASKPASS (see RunAsync); keys are still tried first
            // sftp -b implies BatchMode=yes for ssh; an explicit BatchMode=no is needed for the password prompt
            a.AddRange(new[] { "-o", "BatchMode=no", "-o", "PreferredAuthentications=publickey,keyboard-interactive,password", "-o", "NumberOfPasswordPrompts=1" });
        }
        else
        {
            // key or agent only: BatchMode means ssh never asks anything interactively
            a.AddRange(new[] { "-o", "BatchMode=yes", "-o", "PreferredAuthentications=publickey",
                               "-o", "PasswordAuthentication=no", "-o", "KbdInteractiveAuthentication=no" });
        }
        if (!string.IsNullOrWhiteSpace(p.KeyFile)) { a.Add("-i"); a.Add(p.KeyFile); }
        return a;
    }

    static string Target(RemoteProfile p) =>
        (string.IsNullOrWhiteSpace(p.User) ? "" : p.User + "@") + p.Host;

    /// <summary>Quotes a remote path for an sftp batch line (double quotes in names are not supported).</summary>
    static string Q(string s) => "\"" + s.Replace("\"", "") + "\"";

    /// <summary>
    /// Quotes a local Windows path for an sftp batch line. sftp reads backslashes as escape characters
    /// ("\U" fails), so the path is written with forward slashes, which Windows sftp accepts.
    /// </summary>
    static string QLocal(string s) => Q(s.Replace('\\', '/'));

    /// <summary>
    /// Remote path for an scp argument (host:path). Quotes would reach the server as literal characters,
    /// so spaces are escaped with a backslash instead, and a leading "./" is dropped.
    /// </summary>
    static string ScpRemote(string path)
    {
        if (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        return path.Replace(" ", "\\ ");
    }

    static async Task<string> SftpAsync(RemoteProfile p, string batch, CancellationToken ct)
    {
        // The batch goes into a temporary file, not stdin: ssh would read stdin as the password.
        string batchFile = Path.Combine(Path.GetTempPath(), "fc-sftp-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            File.WriteAllText(batchFile, batch, new UTF8Encoding(false));
            var args = BaseArgs(p);
            args.Add("-b");
            args.Add(batchFile);
            args.Add(Target(p));
            var r = await RunAsync("sftp", args, null, ct, p);
            if (r.Code != 0) throw new RemoteException(Explain(r.Err, r.Out));
            return r.Out;
        }
        finally
        {
            try { File.Delete(batchFile); } catch { }
        }
    }

    static async Task ScpAsync(RemoteProfile p, IList<string> extra, CancellationToken ct)
    {
        var args = BaseArgs(p);
        args.AddRange(extra);
        var r = await RunAsync("scp", args, null, ct, p);
        if (r.Code != 0) throw new RemoteException(Explain(r.Err, r.Out));
    }

    /// <summary>Turns typical OpenSSH failures into a message the user can act on; otherwise the last line of output.</summary>
    static string Explain(string err, string output)
    {
        string all = err + "\n" + output;
        if (all.Contains("Host key verification failed", StringComparison.OrdinalIgnoreCase) ||
            all.Contains("No ECDSA host key", StringComparison.OrdinalIgnoreCase) ||
            all.Contains("REMOTE HOST IDENTIFICATION HAS CHANGED", StringComparison.OrdinalIgnoreCase))
            return Tr("The host key is not trusted. Connect once with ssh (for example: ssh user@host), compare the fingerprint with the server, then try again. A changed host key is refused on purpose.");
        if (all.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
            return Tr("Login was refused. Check the user name, the password or the key file.");
        return LastLine(err, output);
    }

    static string LastLine(string err, string output)
    {
        foreach (var text in new[] { err, output })
        {
            var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (lines.Count > 0) return lines[^1];
        }
        return Tr("Remote operation failed.");
    }

    /// <summary>
    /// Runs ssh, sftp or scp. For password logins ssh asks this program (SSH_ASKPASS) for the password;
    /// the program is the app itself in askpass mode (see Program.cs). The password travels only in the
    /// environment of the ssh process, never on the command line or in a file.
    /// </summary>
    static async Task<(int Code, string Out, string Err)> RunAsync(string exe, IList<string> args, string stdin,
        CancellationToken ct, RemoteProfile p)
    {
        if (p != null && p.PasswordLogin && string.IsNullOrEmpty(p.Password))
            throw new RemoteException(Tr("Enter the password to connect."));
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (p != null && p.PasswordLogin)
        {
            psi.Environment["SSH_ASKPASS"] = Environment.ProcessPath!;
            psi.Environment["SSH_ASKPASS_REQUIRE"] = "force";   // use the askpass program even without a console
            psi.Environment[AskpassVariable] = p.Password;
        }

        Process proc;
        try { proc = Process.Start(psi)!; }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new RemoteException(Tr("The OpenSSH client (ssh, sftp, scp) was not found. Install 'OpenSSH Client' under Windows optional features."));
        }
        using (proc)
        using (ct.Register(() => { try { if (!proc.HasExited) proc.Kill(true); } catch { } }))
        {
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            try { await proc.StandardInput.WriteAsync(stdin ?? ""); } catch { }   // ignore a closed pipe if ssh exits early
            proc.StandardInput.Close();
            await proc.WaitForExitAsync();
            string o = await outTask, e = await errTask;
            ct.ThrowIfCancellationRequested();
            return (proc.ExitCode, o, e);
        }
    }
}
