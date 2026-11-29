using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;

namespace FileCommander;

public enum OpKind { Copy, Move, Delete, Pack, Unpack, PackTar, PackTarGz, UnpackTar, Encrypt, Decrypt }

/// <summary>
/// Background file operation (copy / move / delete / zip / unzip) with progress,
/// pause, cancel, overwrite prompts and retry/skip error handling.
/// </summary>
public sealed class FileOperation
{
    enum Conflict { Overwrite, Skip, Rename }

    public readonly OpKind Kind;
    readonly List<string> sources;
    readonly string target;
    readonly string newName;
    readonly Form owner;
    readonly string secret;   // password for Encrypt / Decrypt
    ProgressForm ui;

    // progress state (read by the UI timer)
    public string CurrentFile = "", CurrentTarget = "";
    public long TotalBytes, DoneBytes, FileBytes, FileDone;
    public int TotalFiles, DoneFiles;
    public volatile bool Scanning = true;
    public volatile bool CancelRequested;
    public readonly ManualResetEventSlim Running = new(true);

    int overwriteMode;     // 0 ask, 1 overwrite all, 2 skip all, 3 overwrite older
    bool skipAllErrors;
    int errorsSkipped;

    FileOperation(Form owner, OpKind kind, IEnumerable<string> sources, string target, string newName, string secret)
    {
        this.owner = owner;
        this.secret = secret;
        Kind = kind;
        this.sources = sources.ToList();
        this.target = target;
        this.newName = newName;
    }

    public static void Start(Form owner, OpKind kind, IList<string> sources, string target, string newName, Action done, string secret = null)
    {
        if (sources == null || sources.Count == 0) return;
        if (kind is OpKind.Copy or OpKind.Move)
        {
            if (string.IsNullOrEmpty(target)) return;
            foreach (var s in sources)
            {
                if (Directory.Exists(s) && (Util.SamePath(s, target) || Util.IsSubPathOf(target, s)))
                {
                    MessageBox.Show(owner, $"Cannot {kind.ToString().ToLower()} a folder into itself:\n{s}",
                        "File Commander", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
        }
        new FileOperation(owner, kind, sources, target, newName, secret).Run(done);
    }

    async void Run(Action done)
    {
        ui = new ProgressForm(this);
        ui.Begin(owner);
        string error = null;
        try { await Task.Run(Work); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { error = ex.Message; }
        ui.Finish();
        if (error != null)
            MessageBox.Show(owner, error, "File Commander", MessageBoxButtons.OK, MessageBoxIcon.Error);
        else if (errorsSkipped > 0)
            MessageBox.Show(owner, Fmt("{0} item(s) were skipped because of errors.", errorsSkipped), "File Commander",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        done?.Invoke();
    }

    void Check()
    {
        Running.Wait();
        if (CancelRequested) throw new OperationCanceledException();
    }

    int Ask(string title, string text, params string[] buttons) =>
        (int)ui.Invoke(new Func<int>(() => ChoiceDialog.Show(ui.Visible ? ui : owner, title, text, buttons)));

    // =====================================================================
    void Work()
    {
        Scan();
        Scanning = false;
        switch (Kind)
        {
            case OpKind.Copy:
            case OpKind.Move:
                TryIO($"Create folder {target}", () => Directory.CreateDirectory(target));
                foreach (var s in sources)
                {
                    Check();
                    string name = newName ?? Path.GetFileName(s.TrimEnd('\\'));
                    string dest = Path.Combine(target, name);
                    bool isDir = Directory.Exists(s);
                    if (Kind == OpKind.Copy)
                    {
                        if (isDir) CopyDir(s, dest, false); else CopyFile(s, dest, false);
                    }
                    else MoveItem(s, dest, isDir);
                }
                break;

            case OpKind.Delete:
                foreach (var s in sources)
                {
                    Check();
                    if (Directory.Exists(s)) DeleteDir(s); else DeleteFile(s);
                }
                break;

            case OpKind.Pack:
                try { DoPack(); }
                catch (OperationCanceledException) { try { File.Delete(target); } catch { } throw; }
                break;

            case OpKind.Unpack:
                DoUnpack();
                break;

            case OpKind.PackTar:
            case OpKind.PackTarGz:
                try { DoPackTar(Kind == OpKind.PackTarGz); }
                catch (OperationCanceledException) { try { File.Delete(target); } catch { } throw; }
                break;

            case OpKind.UnpackTar:
                DoUnpackTar();
                break;

            case OpKind.Encrypt:
            case OpKind.Decrypt:
                DoCrypt();
                break;
        }
    }

    void Scan()
    {
        foreach (var s in sources)
        {
            Check();
            CurrentFile = s;
            if (Kind == OpKind.Unpack)
            {
                try
                {
                    using var z = ZipFile.OpenRead(s);
                    foreach (var e in z.Entries) { TotalFiles++; TotalBytes += e.Length; }
                }
                catch { }
                continue;
            }
            if (File.Exists(s))
            {
                TotalFiles++;
                if (Kind != OpKind.Delete) TotalBytes += SafeLength(s);
            }
            else if (Directory.Exists(s))
            {
                if (Kind == OpKind.Move && Util.SameVolume(s, target)) { TotalFiles++; continue; }
                try
                {
                    foreach (var f in new DirectoryInfo(s).EnumerateFiles("*", Util.Recursive))
                    {
                        TotalFiles++;
                        if (Kind != OpKind.Delete) TotalBytes += f.Length;
                        if ((TotalFiles & 255) == 0) Check();
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
        }
    }

    static long SafeLength(string f)
    {
        try { return new FileInfo(f).Length; } catch { return 0; }
    }

    bool TryIO(string what, Action a)
    {
        while (true)
        {
            Check();
            try { a(); return true; }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                if (skipAllErrors) { errorsSkipped++; return false; }
                int r = Ask(Tr("Error"), $"{what}\n\n{ex.Message}", Tr("Retry"), Tr("Skip"), Tr("Skip all"), Tr("Cancel"));
                switch (r)
                {
                    case 0: continue;
                    case 1: errorsSkipped++; return false;
                    case 2: skipAllErrors = true; errorsSkipped++; return false;
                    default: throw new OperationCanceledException();
                }
            }
        }
    }

    Conflict ResolveConflict(string dest, long srcLen, DateTime srcTime)
    {
        DateTime dstTime = File.GetLastWriteTime(dest);
        switch (overwriteMode)
        {
            case 1: return Conflict.Overwrite;
            case 2: return Conflict.Skip;
            case 3: return srcTime > dstTime.AddSeconds(2) ? Conflict.Overwrite : Conflict.Skip;
        }
        long dstLen = SafeLength(dest);
        string text = Fmt("The target file already exists:\n{0}", dest) + "\n\n" +
                      $"{Tr("New:"),-10} {Util.FormatSize(srcLen),12}   {srcTime:yyyy-MM-dd HH:mm:ss}{(srcTime > dstTime.AddSeconds(2) ? Tr("  (newer)") : "")}\n" +
                      $"{Tr("Existing:"),-10} {Util.FormatSize(dstLen),12}   {dstTime:yyyy-MM-dd HH:mm:ss}{(dstTime > srcTime.AddSeconds(2) ? Tr("  (newer)") : "")}";
        int r = Ask(Tr("Overwrite?"), text, Tr("Overwrite"), Tr("Overwrite all"), Tr("Skip"), Tr("Skip all"), Tr("Overwrite all older"), Tr("Rename"), Tr("Cancel"));
        switch (r)
        {
            case 0: return Conflict.Overwrite;
            case 1: overwriteMode = 1; return Conflict.Overwrite;
            case 2: return Conflict.Skip;
            case 3: overwriteMode = 2; return Conflict.Skip;
            case 4: overwriteMode = 3; return srcTime > dstTime.AddSeconds(2) ? Conflict.Overwrite : Conflict.Skip;
            case 5: return Conflict.Rename;
            default: throw new OperationCanceledException();
        }
    }

    void Pump(Stream input, Stream output)
    {
        var buf = new byte[1 << 20];
        int n;
        while ((n = input.Read(buf, 0, buf.Length)) > 0)
        {
            Check();
            output.Write(buf, 0, n);
            FileDone += n;
            DoneBytes += n;
        }
    }

    // =====================================================================
    //  Copy
    // =====================================================================
    bool CopyFile(string src, string dest, bool deleteSource)
    {
        Check();
        long len = SafeLength(src);
        CurrentFile = src;
        CurrentTarget = dest;
        FileBytes = len;
        FileDone = 0;

        if (Util.SamePath(src, dest)) dest = Util.UniqueName(dest);
        else if (Directory.Exists(dest))
        {
            TryIO($"Copy {src}", () => throw new IOException("A folder with the same name already exists in the target."));
            DoneBytes += len; DoneFiles++;
            return false;
        }
        else if (File.Exists(dest))
        {
            var r = ResolveConflict(dest, len, File.GetLastWriteTime(src));
            if (r == Conflict.Skip) { DoneBytes += len; DoneFiles++; return false; }
            if (r == Conflict.Rename) dest = Util.UniqueName(dest);
        }
        CurrentTarget = dest;

        long before = DoneBytes;
        bool ok = TryIO($"Copy {src}\nto {dest}", () =>
        {
            DoneBytes = before;
            FileDone = 0;
            try
            {
                using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan))
                {
                    if (File.Exists(dest)) Util.ClearAttributes(dest);
                    using var output = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1);
                    if (input.Length > 0) output.SetLength(input.Length);
                    Pump(input, output);
                }
                var fi = new FileInfo(src);
                File.SetCreationTimeUtc(dest, fi.CreationTimeUtc);
                File.SetLastWriteTimeUtc(dest, fi.LastWriteTimeUtc);
                File.SetAttributes(dest, fi.Attributes);
            }
            catch (OperationCanceledException)
            {
                try { File.Delete(dest); } catch { }
                throw;
            }
        });
        if (!ok) DoneBytes = before + len;
        DoneFiles++;
        if (ok && deleteSource)
            TryIO($"Delete {src}", () => { Util.ClearAttributes(src); File.Delete(src); });
        return ok;
    }

    void CopyDir(string src, string dest, bool deleteSource)
    {
        Check();
        if (Util.SamePath(src, dest)) dest = Util.UniqueName(dest);
        if (File.Exists(dest))
        {
            TryIO($"Copy folder {src}", () => throw new IOException("A file with the same name already exists in the target."));
            return;
        }
        if (!TryIO($"Create folder {dest}", () => Directory.CreateDirectory(dest))) return;

        string[] files = Array.Empty<string>(), dirs = Array.Empty<string>();
        TryIO($"Read folder {src}", () => { files = Directory.GetFiles(src); dirs = Directory.GetDirectories(src); });
        foreach (var f in files) CopyFile(f, Path.Combine(dest, Path.GetFileName(f)), deleteSource);
        foreach (var d in dirs) CopyDir(d, Path.Combine(dest, Path.GetFileName(d)), deleteSource);

        try
        {
            var di = new DirectoryInfo(src);
            Directory.SetLastWriteTimeUtc(dest, di.LastWriteTimeUtc);
            var keep = di.Attributes & (FileAttributes.Hidden | FileAttributes.System);
            if (keep != 0) File.SetAttributes(dest, File.GetAttributes(dest) | keep);
        }
        catch { }

        if (deleteSource)
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(src).Any())
                {
                    File.SetAttributes(src, FileAttributes.Normal);
                    Directory.Delete(src);
                }
            }
            catch { }
        }
    }

    // =====================================================================
    //  Move
    // =====================================================================
    void MoveItem(string src, string dest, bool isDir)
    {
        Check();
        CurrentFile = src;
        CurrentTarget = dest;
        if (string.Equals(src.TrimEnd('\\'), dest.TrimEnd('\\'), StringComparison.Ordinal)) { DoneFiles++; return; }

        if (!Util.SameVolume(src, dest))
        {
            if (isDir) CopyDir(src, dest, true); else CopyFile(src, dest, true);
            return;
        }

        if (isDir)
        {
            if (Directory.Exists(dest) && !Util.SamePath(src, dest)) MergeMove(src, dest);
            else TryIO($"Move {src}", () => MoveDirectory(src, dest));
            DoneFiles++;
            return;
        }

        long len = SafeLength(src);
        if (File.Exists(dest) && !Util.SamePath(src, dest))
        {
            var r = ResolveConflict(dest, len, File.GetLastWriteTime(src));
            if (r == Conflict.Skip) { DoneFiles++; DoneBytes += len; return; }
            if (r == Conflict.Rename) dest = Util.UniqueName(dest);
            else TryIO($"Overwrite {dest}", () => Util.ClearAttributes(dest));
        }
        string d2 = dest;
        TryIO($"Move {src}\nto {d2}", () => File.Move(src, d2, true));
        DoneFiles++;
        DoneBytes += len;
    }

    static void MoveDirectory(string src, string dest)
    {
        if (Util.SamePath(src, dest))
        {
            // case-only rename
            string tmp = src.TrimEnd('\\') + ".~fc" + Guid.NewGuid().ToString("N")[..8];
            Directory.Move(src, tmp);
            Directory.Move(tmp, dest);
        }
        else Directory.Move(src, dest);
    }

    void MergeMove(string src, string dest)
    {
        string[] files = Array.Empty<string>(), dirs = Array.Empty<string>();
        TryIO($"Read folder {src}", () => { files = Directory.GetFiles(src); dirs = Directory.GetDirectories(src); });
        foreach (var f in files) MoveItem(f, Path.Combine(dest, Path.GetFileName(f)), false);
        foreach (var d in dirs) MoveItem(d, Path.Combine(dest, Path.GetFileName(d)), true);
        try
        {
            if (!Directory.EnumerateFileSystemEntries(src).Any())
            {
                File.SetAttributes(src, FileAttributes.Normal);
                Directory.Delete(src);
            }
        }
        catch { }
    }

    // =====================================================================
    //  Delete (permanent)
    // =====================================================================
    void DeleteFile(string f)
    {
        Check();
        CurrentFile = f;
        TryIO($"Delete {f}", () => { Util.ClearAttributes(f); File.Delete(f); });
        DoneFiles++;
    }

    void DeleteDir(string d)
    {
        Check();
        CurrentFile = d;
        FileAttributes attr = 0;
        if (!TryIO($"Read {d}", () => attr = File.GetAttributes(d))) return;
        if ((attr & FileAttributes.ReparsePoint) != 0)
        {
            // junction / symlink: remove the link only, never its target contents
            TryIO($"Delete link {d}", () => Directory.Delete(d, false));
            return;
        }
        string[] files = Array.Empty<string>(), dirs = Array.Empty<string>();
        TryIO($"Read folder {d}", () => { files = Directory.GetFiles(d); dirs = Directory.GetDirectories(d); });
        foreach (var f in files) DeleteFile(f);
        foreach (var sub in dirs) DeleteDir(sub);
        TryIO($"Delete folder {d}", () =>
        {
            File.SetAttributes(d, FileAttributes.Normal);
            Directory.Delete(d, false);
        });
    }

    // =====================================================================
    //  ZIP
    // =====================================================================
    void DoPack()
    {
        using var fs = new FileStream(target, FileMode.Create, FileAccess.Write);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var s in sources)
        {
            Check();
            string name = Path.GetFileName(s.TrimEnd('\\'));
            if (Directory.Exists(s)) PackDir(zip, s, name); else PackFile(zip, s, name);
        }
    }

    void PackDir(ZipArchive zip, string dir, string entryName)
    {
        Check();
        zip.CreateEntry(entryName.Replace('\\', '/') + "/");
        string[] files = Array.Empty<string>(), dirs = Array.Empty<string>();
        TryIO($"Read folder {dir}", () => { files = Directory.GetFiles(dir); dirs = Directory.GetDirectories(dir); });
        foreach (var f in files) PackFile(zip, f, entryName + "/" + Path.GetFileName(f));
        foreach (var d in dirs) PackDir(zip, d, entryName + "/" + Path.GetFileName(d));
    }

    void PackFile(ZipArchive zip, string path, string entryName)
    {
        if (Util.SamePath(path, target)) return;
        Check();
        CurrentFile = path;
        CurrentTarget = target + " › " + entryName;
        FileBytes = SafeLength(path);
        FileDone = 0;
        long before = DoneBytes;
        bool ok = TryIO($"Pack {path}", () =>
        {
            DoneBytes = before;
            FileDone = 0;
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var e = zip.CreateEntry(entryName.Replace('\\', '/'), CompressionLevel.Optimal);
            var t = File.GetLastWriteTime(path);
            if (t.Year < 1980) t = new DateTime(1980, 1, 1);
            if (t.Year > 2107) t = new DateTime(2107, 12, 31);
            e.LastWriteTime = t;
            using var es = e.Open();
            Pump(input, es);
        });
        if (!ok) DoneBytes = before + FileBytes;
        DoneFiles++;
    }

    // =====================================================================
    //  TAR / TAR.GZ
    // =====================================================================
    void DoPackTar(bool gz)
    {
        using var fs = new FileStream(target, FileMode.Create, FileAccess.Write);
        Stream stream = gz ? new GZipStream(fs, CompressionLevel.Optimal, leaveOpen: true) : fs;
        try
        {
            using var tw = new TarWriter(stream, TarEntryFormat.Pax, leaveOpen: true);
            foreach (var s in sources)
            {
                Check();
                string name = Path.GetFileName(s.TrimEnd('\\'));
                if (Directory.Exists(s)) PackTarDir(tw, s, name); else PackTarFile(tw, s, name);
            }
        }
        finally { if (gz) stream.Dispose(); }   // finishes the gzip stream; fs is closed by the using above
    }

    void PackTarDir(TarWriter tw, string dir, string entryName)
    {
        Check();
        tw.WriteEntry(new PaxTarEntry(TarEntryType.Directory, entryName.Replace('\\', '/')));
        string[] files = Array.Empty<string>(), dirs = Array.Empty<string>();
        TryIO($"Read folder {dir}", () => { files = Directory.GetFiles(dir); dirs = Directory.GetDirectories(dir); });
        foreach (var f in files) PackTarFile(tw, f, entryName + "/" + Path.GetFileName(f));
        foreach (var d in dirs) PackTarDir(tw, d, entryName + "/" + Path.GetFileName(d));
    }

    void PackTarFile(TarWriter tw, string path, string entryName)
    {
        if (Util.SamePath(path, target)) return;
        Check();
        CurrentFile = path;
        CurrentTarget = target + " › " + entryName;
        FileBytes = SafeLength(path);
        FileDone = 0;
        long before = DoneBytes;
        bool ok = TryIO($"Pack {path}", () =>
        {
            DoneBytes = before;
            FileDone = 0;
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            tw.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, entryName.Replace('\\', '/'))
            {
                ModificationTime = new DateTimeOffset(File.GetLastWriteTime(path)),
                DataStream = new ProgressReadStream(input, this)
            });
        });
        if (!ok) DoneBytes = before + FileBytes;
        DoneFiles++;
    }

    /// <summary>Read wrapper that reports progress and honours cancel/pause while a file is added to a tar.</summary>
    sealed class ProgressReadStream : Stream
    {
        readonly Stream inner;
        readonly FileOperation op;

        public ProgressReadStream(Stream inner, FileOperation op) { this.inner = inner; this.op = op; }

        public override bool CanRead => true;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            op.Check();
            int n = inner.Read(buffer, offset, count);
            op.FileDone += n;
            op.DoneBytes += n;
            return n;
        }
    }

    void DoUnpackTar()
    {
        string destRoot = Path.GetFullPath(target);
        string rootWithSep = Util.WithSep(destRoot);
        TryIO($"Create folder {destRoot}", () => Directory.CreateDirectory(destRoot));
        foreach (var src in sources)
        {
            Check();
            if (Directory.Exists(src)) continue;
            Stream raw = null;
            if (!TryIO($"Open archive {src}", () => raw = OpenTarStream(src))) continue;
            using (raw)
            {
                var tr = new TarReader(raw, leaveOpen: true);
                while (true)
                {
                    Check();
                    TarEntry e = null;
                    if (!TryIO($"Read archive {src}", () => e = tr.GetNextEntry(copyData: false))) break;
                    if (e == null) break;
                    ExtractTarEntry(src, e, destRoot, rootWithSep);
                }
            }
        }
    }

    void ExtractTarEntry(string src, TarEntry e, string destRoot, string rootWithSep)
    {
        string full = Path.GetFullPath(Path.Combine(destRoot, e.Name));
        if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase)) { DoneFiles++; return; }   // path traversal guard
        CurrentFile = src + " › " + e.Name;
        CurrentTarget = full;
        FileBytes = e.Length;
        FileDone = 0;
        if (e.EntryType == TarEntryType.Directory)
        {
            TryIO($"Create folder {full}", () => Directory.CreateDirectory(full));
            DoneFiles++;
            return;
        }
        // links and devices are not extracted (a link could point outside the target folder)
        if (e.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
        {
            DoneFiles++;
            return;
        }
        TryIO($"Create folder for {full}", () => Directory.CreateDirectory(Path.GetDirectoryName(full)!));
        if (File.Exists(full))
        {
            var r = ResolveConflict(full, e.Length, e.ModificationTime.LocalDateTime);
            if (r == Conflict.Skip) { DoneBytes += e.Length; DoneFiles++; return; }
            if (r == Conflict.Rename) full = Util.UniqueName(full);
            else TryIO($"Overwrite {full}", () => Util.ClearAttributes(full));
        }
        long before = DoneBytes;
        string outPath = full;
        bool ok = TryIO($"Extract {e.Name}", () =>
        {
            DoneBytes = before;
            FileDone = 0;
            using var o = new FileStream(outPath, FileMode.Create, FileAccess.Write);
            if (e.DataStream != null) Pump(e.DataStream, o);
        });
        if (ok) { try { File.SetLastWriteTime(outPath, e.ModificationTime.LocalDateTime); } catch { } }
        else DoneBytes = before + e.Length;
        DoneFiles++;
    }

    /// <summary>Opens a .tar, or a .tar.gz / .tgz (detected by the gzip signature).</summary>
    static Stream OpenTarStream(string path)
    {
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        int b1 = fs.ReadByte(), b2 = fs.ReadByte();
        fs.Position = 0;
        if (b1 == 0x1f && b2 == 0x8b) return new GZipStream(fs, CompressionMode.Decompress);
        return fs;
    }

    // =====================================================================
    //  Encrypt / decrypt
    // =====================================================================
    void DoCrypt()
    {
        foreach (var s in sources)
        {
            Check();
            if (Directory.Exists(s)) continue;
            bool hasExt = s.EndsWith(FileCrypto.Extension, StringComparison.OrdinalIgnoreCase) && s.Length > FileCrypto.Extension.Length;
            string dst = Kind == OpKind.Encrypt ? s + FileCrypto.Extension
                       : hasExt ? s[..^FileCrypto.Extension.Length] : s + ".dec";
            CryptFile(s, dst);
        }
    }

    void CryptFile(string src, string dst)
    {
        if (File.Exists(dst))
        {
            var r = ResolveConflict(dst, SafeLength(src), File.GetLastWriteTime(src));
            if (r == Conflict.Skip) { DoneBytes += SafeLength(src); DoneFiles++; return; }
            if (r == Conflict.Rename) dst = Util.UniqueName(dst);
        }
        Check();
        CurrentFile = src;
        CurrentTarget = dst;
        FileBytes = SafeLength(src);
        FileDone = 0;
        long before = DoneBytes;
        string outPath = dst;
        bool opened = false;
        bool ok = TryIO(Kind == OpKind.Encrypt ? $"Encrypt {src}" : $"Decrypt {src}", () =>
        {
            DoneBytes = before;
            FileDone = 0;
            using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var output = new FileStream(outPath, FileMode.Create, FileAccess.Write);
            opened = true;
            Action<int> progress = n => { Check(); FileDone += n; DoneBytes += n; };
            if (Kind == OpKind.Encrypt) FileCrypto.Encrypt(input, output, secret, progress);
            else FileCrypto.Decrypt(input, output, secret, progress);
        });
        if (!ok)
        {
            DoneBytes = before + FileBytes;
            if (opened) { try { File.Delete(outPath); } catch { } }   // remove a partial result, never a file we did not touch
        }
        DoneFiles++;
    }

    void DoUnpack()
    {
        string destRoot = Path.GetFullPath(target);
        string rootWithSep = Util.WithSep(destRoot);
        TryIO($"Create folder {destRoot}", () => Directory.CreateDirectory(destRoot));
        foreach (var zipPath in sources)
        {
            Check();
            ZipArchive zip = null;
            if (!TryIO($"Open archive {zipPath}", () => zip = ZipFile.OpenRead(zipPath))) continue;
            using (zip)
            {
                foreach (var e in zip.Entries)
                {
                    Check();
                    string full = Path.GetFullPath(Path.Combine(destRoot, e.FullName));
                    if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase)) { DoneFiles++; continue; } // zip-slip guard
                    CurrentFile = zipPath + " › " + e.FullName;
                    CurrentTarget = full;
                    FileBytes = e.Length;
                    FileDone = 0;
                    if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\'))
                    {
                        TryIO($"Create folder {full}", () => Directory.CreateDirectory(full));
                        DoneFiles++;
                        continue;
                    }
                    TryIO($"Create folder for {full}", () => Directory.CreateDirectory(Path.GetDirectoryName(full)!));
                    if (File.Exists(full))
                    {
                        var r = ResolveConflict(full, e.Length, e.LastWriteTime.LocalDateTime);
                        if (r == Conflict.Skip) { DoneBytes += e.Length; DoneFiles++; continue; }
                        if (r == Conflict.Rename) full = Util.UniqueName(full);
                        else TryIO($"Overwrite {full}", () => Util.ClearAttributes(full));
                    }
                    long before = DoneBytes;
                    string outPath = full;
                    bool ok = TryIO($"Extract {e.FullName}", () =>
                    {
                        DoneBytes = before;
                        FileDone = 0;
                        using var es = e.Open();
                        using var o = new FileStream(outPath, FileMode.Create, FileAccess.Write);
                        Pump(es, o);
                    });
                    if (ok) { try { File.SetLastWriteTime(outPath, e.LastWriteTime.LocalDateTime); } catch { } }
                    else DoneBytes = before + e.Length;
                    DoneFiles++;
                }
            }
        }
    }
}

/// <summary>Progress window for a FileOperation. Shown only if the operation takes longer than ~350 ms.</summary>
public sealed class ProgressForm : Form
{
    readonly FileOperation op;
    readonly Label lblOp, lblFrom, lblTo, lblStats;
    readonly ProgressBar pbFile, pbTotal;
    readonly Button btnPause, btnCancel;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 150 };
    readonly System.Windows.Forms.Timer delay = new() { Interval = 350 };
    readonly Stopwatch sw = new();
    Form ownerForm;
    bool finished, allowClose;

    public ProgressForm(FileOperation op)
    {
        this.op = op;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = Verb;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        ClientSize = new Size(560, 214);
        StartPosition = FormStartPosition.Manual;

        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(12, 10, 12, 8) };
        lblOp = MakeLabel(true);
        lblFrom = MakeLabel(false);
        lblTo = MakeLabel(false);
        lblStats = MakeLabel(false);
        pbFile = new ProgressBar { Dock = DockStyle.Fill, Maximum = 1000, Height = 14, Margin = new Padding(0, 4, 0, 2) };
        pbTotal = new ProgressBar { Dock = DockStyle.Fill, Maximum = 1000, Height = 18, Margin = new Padding(0, 2, 0, 4), MarqueeAnimationSpeed = 30 };
        btnPause = new Button { Text = Tr("Pause"), Size = new Size(90, 28) };
        btnCancel = new Button { Text = Tr("Cancel"), Size = new Size(90, 28) };
        btnPause.Click += (s, e) => TogglePause();
        btnCancel.Click += (s, e) => RequestCancel();
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
        buttons.Controls.Add(btnCancel);
        buttons.Controls.Add(btnPause);
        table.Controls.Add(lblOp, 0, 0);
        table.Controls.Add(lblFrom, 0, 1);
        table.Controls.Add(lblTo, 0, 2);
        table.Controls.Add(pbFile, 0, 3);
        table.Controls.Add(pbTotal, 0, 4);
        table.Controls.Add(lblStats, 0, 5);
        table.Controls.Add(buttons, 0, 6);
        Controls.Add(table);
        CancelButton = btnCancel;
        ResumeLayout(false);
        ThemeManager.Apply(this);

        timer.Tick += (s, e) => UpdateUi();
        delay.Tick += (s, e) =>
        {
            delay.Stop();
            if (finished) return;
            var o = ownerForm;
            Location = new Point(o.Left + (o.Width - Width) / 2, o.Top + (o.Height - Height) / 2);
            UpdateUi();
            Show(o);
            timer.Start();
        };
        if (op.Kind == OpKind.Delete) { lblTo.Visible = false; pbFile.Visible = false; }
    }

    static Label MakeLabel(bool bold) => new()
    {
        Dock = DockStyle.Fill,
        AutoEllipsis = true,
        Height = 20,
        TextAlign = ContentAlignment.MiddleLeft,
        Margin = Padding.Empty,
        Font = bold ? new Font(ThemeManager.UiFont, FontStyle.Bold) : ThemeManager.UiFont
    };

    string Verb => op.Kind switch
    {
        OpKind.Copy => Tr("Copying"),
        OpKind.Move => Tr("Moving"),
        OpKind.Delete => Tr("Deleting"),
        OpKind.Pack or OpKind.PackTar or OpKind.PackTarGz => Tr("Packing"),
        OpKind.Encrypt => Tr("Encrypting"),
        OpKind.Decrypt => Tr("Decrypting"),
        _ => Tr("Extracting")
    };

    public void Begin(Form owner)
    {
        ownerForm = owner;
        _ = Handle; // create handle so the worker can Invoke prompts
        sw.Start();
        delay.Start();
    }

    public void Finish()
    {
        finished = true;
        allowClose = true;
        delay.Stop();
        timer.Stop();
        Close();
        Dispose();
    }

    void TogglePause()
    {
        if (op.Running.IsSet)
        {
            op.Running.Reset();
            sw.Stop();
            btnPause.Text = Tr("Resume");
        }
        else
        {
            op.Running.Set();
            sw.Start();
            btnPause.Text = Tr("Pause");
        }
    }

    void RequestCancel()
    {
        op.CancelRequested = true;
        op.Running.Set();
        btnCancel.Enabled = false;
        btnPause.Enabled = false;
        lblOp.Text = Tr("Cancelling…");
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!allowClose)
        {
            e.Cancel = true;
            RequestCancel();
        }
        base.OnFormClosing(e);
    }

    void UpdateUi()
    {
        if (op.CancelRequested) return;
        if (op.Scanning)
        {
            pbTotal.Style = ProgressBarStyle.Marquee;
            lblOp.Text = Fmt("Scanning…  {0} files, {1}", op.TotalFiles.ToString("N0"), Util.FormatSize(op.TotalBytes));
            lblFrom.Text = op.CurrentFile;
            return;
        }
        pbTotal.Style = ProgressBarStyle.Continuous;
        long tb = op.TotalBytes, db = op.DoneBytes;
        double total = tb > 0 ? (double)db / tb : op.TotalFiles > 0 ? (double)op.DoneFiles / op.TotalFiles : 0;
        total = Math.Clamp(total, 0, 1);
        pbTotal.Value = (int)(total * 1000);
        long fb = op.FileBytes;
        pbFile.Value = fb > 0 ? (int)Math.Clamp(op.FileDone * 1000 / fb, 0, 1000) : 0;

        lblOp.Text = Fmt("{0}  {1} of {2} files", Verb, op.DoneFiles.ToString("N0"), op.TotalFiles.ToString("N0")) + (op.Running.IsSet ? "" : Tr("   (paused)"));
        lblFrom.Text = (op.Kind == OpKind.Delete ? "" : Tr("From:  ")) + op.CurrentFile;
        lblTo.Text = Tr("To:  ") + op.CurrentTarget;

        double secs = Math.Max(0.1, sw.Elapsed.TotalSeconds);
        string stats = "";
        if (tb > 0)
        {
            double speed = db / secs;
            stats = $"{Util.FormatSize(db)} / {Util.FormatSize(tb)}    {Util.FormatSize((long)speed)}/s";
            if (speed > 0 && db < tb)
            {
                var eta = TimeSpan.FromSeconds((tb - db) / speed);
                stats += Tr("    remaining ") + eta.ToString("hh\\:mm\\:ss");
            }
        }
        lblStats.Text = stats;
        Text = $"{(int)(total * 100)}% – {Verb}";
    }
}
