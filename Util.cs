using System.ComponentModel;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace FileCommander;

public enum CompareMark { None, Newer, Older, Unique, Different, Equal }

public class FileItem
{
    public string Name = "";
    public string FullPath = "";
    public bool IsDir;
    public bool IsParent;
    public long Size = -1;          // dirs: -1 unknown, -2 calculating, >=0 calculated
    public DateTime Modified;
    public FileAttributes Attr;
    public CompareMark Mark;

    public string Ext
    {
        get
        {
            if (IsDir) return "";
            int i = Name.LastIndexOf('.');
            return i > 0 ? Name[(i + 1)..] : "";
        }
    }

    public string BaseName
    {
        get
        {
            if (IsDir) return Name;
            int i = Name.LastIndexOf('.');
            return i > 0 ? Name[..i] : Name;
        }
    }

    public static FileItem From(FileSystemInfo f) => new()
    {
        Name = f.Name,
        FullPath = f.FullName,
        IsDir = f is DirectoryInfo,
        Size = f is FileInfo fi ? fi.Length : -1,
        Modified = f.LastWriteTime,
        Attr = f.Attributes
    };
}

static class Util
{
    public static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = 0
    };

    public static string FormatSize(long b)
    {
        if (b < 0) return "";
        if (b < 1024) return $"{b:N0} B";
        string[] u = { "KB", "MB", "GB", "TB", "PB" };
        double d = b;
        int i = -1;
        while (d >= 1024 && i < u.Length - 1) { d /= 1024; i++; }
        return $"{d:0.##} {u[i]}";
    }

    public static string AttrString(FileAttributes a) =>
        string.Concat(
            (a & FileAttributes.ReadOnly) != 0 ? "r" : "-",
            (a & FileAttributes.Archive) != 0 ? "a" : "-",
            (a & FileAttributes.Hidden) != 0 ? "h" : "-",
            (a & FileAttributes.System) != 0 ? "s" : "-");

    static string Full(string p)
    {
        try { return Path.GetFullPath(p).TrimEnd('\\', '/'); }
        catch { return p.TrimEnd('\\', '/'); }
    }

    public static bool SamePath(string a, string b) =>
        a != null && b != null && string.Equals(Full(a), Full(b), StringComparison.OrdinalIgnoreCase);

    public static string WithSep(string p) => p.EndsWith('\\') ? p : p + "\\";

    /// <summary>true if child is strictly inside parent.</summary>
    public static bool IsSubPathOf(string child, string parent)
    {
        string c = WithSep(Full(child)), p = WithSep(Full(parent));
        return c.Length > p.Length && c.StartsWith(p, StringComparison.OrdinalIgnoreCase);
    }

    public static bool SameVolume(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static string NormalizePath(string p)
    {
        if (string.IsNullOrWhiteSpace(p)) return null;
        p = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"'));
        if (p.Length == 2 && p[1] == ':') p += "\\";
        try { p = Path.GetFullPath(p); } catch { return null; }
        if (p.Length > 3 && p.EndsWith('\\')) p = p.TrimEnd('\\');
        return p;
    }

    public static string TabTitle(string path)
    {
        if (string.IsNullOrEmpty(path)) return "?";
        string n = Path.GetFileName(path.TrimEnd('\\'));
        return string.IsNullOrEmpty(n) ? path : n;
    }

    /// <summary>"name - Copy.ext", "name - Copy (2).ext", ...</summary>
    public static string UniqueName(string path)
    {
        string dir = Path.GetDirectoryName(path) ?? "";
        bool isDir = Directory.Exists(path);
        string name = isDir ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
        string ext = isDir ? "" : Path.GetExtension(path);
        for (int i = 1; ; i++)
        {
            string cand = Path.Combine(dir, i == 1 ? $"{name} - Copy{ext}" : $"{name} - Copy ({i}){ext}");
            if (!File.Exists(cand) && !Directory.Exists(cand)) return cand;
        }
    }

    /// <summary>Masks separated by ; or , — prefix with ! to exclude. "*.*" matches everything.</summary>
    public static bool MatchMask(string name, string masks)
    {
        if (string.IsNullOrWhiteSpace(masks)) return true;
        bool anyInclude = false, included = false;
        foreach (var raw in masks.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.StartsWith('!'))
            {
                string ex = raw[1..] == "*.*" ? "*" : raw[1..];
                if (ex.Length > 0 && FileSystemName.MatchesSimpleExpression(ex, name, true)) return false;
                continue;
            }
            anyInclude = true;
            string m = raw == "*.*" ? "*" : raw;
            if (FileSystemName.MatchesSimpleExpression(m, name, true)) included = true;
        }
        return !anyInclude || included;
    }

    public static long DirSize(string path)
    {
        long total = 0;
        try
        {
            foreach (var f in new DirectoryInfo(path).EnumerateFiles("*", Recursive)) total += f.Length;
        }
        catch { }
        return total;
    }

    public static string Quote(string s) => s.Contains(' ') ? "\"" + s + "\"" : s;

    public static void ShellOpen(string path, string workDir, IWin32Window owner)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = workDir });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1155) // no association
        {
            Native.ShellVerb(owner?.Handle ?? IntPtr.Zero, path, "openas");
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, ex.Message, Tr("Open"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    public static bool IsBinary(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buf = new byte[8000];
            int n = fs.Read(buf, 0, buf.Length);
            if (n >= 2 && ((buf[0] == 0xFF && buf[1] == 0xFE) || (buf[0] == 0xFE && buf[1] == 0xFF))) return false;
            return Array.IndexOf(buf, (byte)0, 0, n) >= 0;
        }
        catch { return false; }
    }

    public static bool SupportsRecycleBin(string path)
    {
        if (path.StartsWith(@"\\")) return false;
        try { return new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Fixed; }
        catch { return false; }
    }

    public static void ClearAttributes(string path)
    {
        var a = File.GetAttributes(path);
        const FileAttributes block = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
        if ((a & block) != 0) File.SetAttributes(path, a & ~block);
    }

    public static bool FilesEqual(string a, string b, CancellationToken ct = default)
    {
        using var fa = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        using var fb = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        if (fa.Length != fb.Length) return false;
        var ba = new byte[1 << 20];
        var bb = new byte[1 << 20];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int na = fa.ReadAtLeast(ba, ba.Length, false);
            int nb = fb.ReadAtLeast(bb, bb.Length, false);
            if (na != nb) return false;
            if (na == 0) return true;
            if (!ba.AsSpan(0, na).SequenceEqual(bb.AsSpan(0, nb))) return false;
        }
    }

    public static Font MonoFont(float size = 9.75f)
    {
        size = size * ThemeManager.FontSize / 9f;   // follows the UI font size setting
        try { return new Font("Consolas", size); } catch { return new Font(FontFamily.GenericMonospace, size); }
    }
}

static class IconCache
{
    static ImageList list;
    static readonly Dictionary<string, int> map = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> perFile = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".ico", ".lnk", ".url", ".cur", ".msc", ".scr", ".appref-ms" };

    public static ImageList List => list ??= new ImageList
    {
        ColorDepth = ColorDepth.Depth32Bit,
        ImageSize = SystemInformation.SmallIconSize
    };

    public static int For(FileItem it)
    {
        if (it.IsDir) return Get("<dir>", "folder", Native.FILE_ATTRIBUTE_DIRECTORY, true);
        string ext = Path.GetExtension(it.Name);
        if (perFile.Contains(ext)) return Get("file:" + it.FullPath, it.FullPath, 0, false);
        return Get("ext:" + ext, "file" + ext, Native.FILE_ATTRIBUTE_NORMAL, true);
    }

    public static int ForDrive(DriveInfo d)
    {
        // network / removable drives: generic icon without touching the (possibly slow/offline) device
        if (d.DriveType is DriveType.Network or DriveType.CDRom or DriveType.Removable or DriveType.NoRootDirectory)
            return Get("drvtype:" + d.DriveType, d.Name, Native.FILE_ATTRIBUTE_DIRECTORY, true);
        return Get("drv:" + d.Name, d.Name, 0, false);
    }

    static int Get(string key, string path, uint attr, bool useAttr)
    {
        if (map.TryGetValue(key, out int idx)) return idx;
        idx = -1;
        var info = new Native.SHFILEINFO();
        uint flags = Native.SHGFI_ICON | Native.SHGFI_SMALLICON | (useAttr ? Native.SHGFI_USEFILEATTRIBUTES : 0);
        IntPtr r = Native.SHGetFileInfo(path, attr, ref info, (uint)Marshal.SizeOf(info), flags);
        if (r != IntPtr.Zero && info.hIcon != IntPtr.Zero)
        {
            try
            {
                using var ic = Icon.FromHandle(info.hIcon);
                List.Images.Add(ic.ToBitmap());
                idx = List.Images.Count - 1;
            }
            finally { Native.DestroyIcon(info.hIcon); }
        }
        map[key] = idx;
        return idx;
    }
}
