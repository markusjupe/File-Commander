namespace FileCommander;

/// <summary>
/// TreeSize for a remote server: runs "du -a -b" on the server over ssh and turns the output into the
/// same result the local scanner produces. One login for the whole tree; read-only command.
/// </summary>
static class RemoteSizeScanner
{
    public static async Task<SizeScanner.Result> ScanAsync(RemoteProfile p, string path, CancellationToken ct)
    {
        string command = "LC_ALL=C du -a -b -- " + ShellQuote(path) + " 2>/dev/null";
        var r = await RemoteClient.ExecAsync(p, command, ct);
        if (string.IsNullOrWhiteSpace(r.Out))
            throw new RemoteException(RemoteClient.LastLineOf(r.Err, Tr("Remote operation failed.")));
        return Build(path, r.Out);
    }

    /// <summary>Single-quotes a path for the remote shell.</summary>
    static string ShellQuote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    static string Normalize(string p) => p.Length > 1 ? p.TrimEnd('/') : p;

    static string ParentOf(string p)
    {
        int i = p.LastIndexOf('/');
        if (i < 0) return ".";
        return i == 0 ? "/" : p[..i];
    }

    static SizeScanner.Result Build(string rootPath, string du)
    {
        string root = Normalize(rootPath);
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var raw in du.Split('\n'))
        {
            int tab = raw.IndexOf('\t');
            if (tab <= 0) continue;
            if (!long.TryParse(raw.AsSpan(0, tab), out long size)) continue;
            string p = Normalize(raw[(tab + 1)..].TrimEnd('\r'));
            sizes[p] = size;   // du prints each path once; a directory's size already includes its contents
        }

        // a path that is the parent of another entry is a folder; the rest are files
        var folders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in sizes.Keys)
            if (p != root) folders.Add(ParentOf(p));

        var nodes = new Dictionary<string, SizeNode>(StringComparer.Ordinal);
        foreach (var (p, size) in sizes)
        {
            nodes[p] = new SizeNode
            {
                Name = p == root ? rootPath : p[(p.LastIndexOf('/') + 1)..],
                FullPath = p,
                Size = size,
                Children = new List<SizeNode>()
            };
        }

        var fileEntries = new List<(string path, long size, DateTime mod)>();
        var extensions = new Dictionary<string, (long size, int count)>(StringComparer.OrdinalIgnoreCase);
        var filesByFolder = new Dictionary<string, (long size, int count)>(StringComparer.Ordinal);

        foreach (var (p, node) in nodes)
        {
            if (p == root) continue;
            string parent = ParentOf(p);
            bool isFolder = folders.Contains(p);
            if (isFolder) continue;   // folders are attached below, after their parents exist
            fileEntries.Add((p, node.Size, default));
            string name = node.Name;
            int dot = name.LastIndexOf('.');
            string ext = dot > 0 ? name[dot..].ToLowerInvariant() : Tr("(no extension)");
            extensions[ext] = extensions.TryGetValue(ext, out var e) ? (e.size + node.Size, e.count + 1) : (node.Size, 1);
            filesByFolder[parent] = filesByFolder.TryGetValue(parent, out var f) ? (f.size + node.Size, f.count + 1) : (node.Size, 1);
        }

        // attach folders and one aggregated "[n files]" entry per folder, like the local scanner
        foreach (var (p, node) in nodes)
        {
            if (p == root) continue;
            if (!folders.Contains(p)) continue;
            string parent = ParentOf(p);
            if (nodes.TryGetValue(parent, out var pn)) pn.Children.Add(node);
        }
        foreach (var (folder, agg) in filesByFolder)
        {
            if (!nodes.TryGetValue(folder, out var fnode)) continue;
            fnode.Children.Add(new SizeNode
            {
                Name = agg.count == 1 ? Tr("[1 file]") : Fmt("[{0} files]", agg.count.ToString("N0")),
                FullPath = folder,
                Size = agg.size,
                Files = agg.count,
                IsFilesNode = true
            });
        }

        // counts and ordering, bottom-up
        SizeNode root0 = nodes.TryGetValue(root, out var r) ? r : new SizeNode { Name = rootPath, FullPath = root, Children = new() };
        Count(root0);
        Sort(root0);

        var top = fileEntries.OrderByDescending(x => x.size).Take(ScanContext.TopN).ToList();
        var exts = extensions.Select(kv => (kv.Key, kv.Value.size, kv.Value.count)).OrderByDescending(x => x.size).ToList();
        return new SizeScanner.Result { Root = root0, TopFiles = top, Extensions = exts };
    }

    /// <summary>Sets Files and Folders (recursive counts) and returns them.</summary>
    static (int files, int folders) Count(SizeNode n)
    {
        int files = 0, folders = 0;
        foreach (var c in n.Children)
        {
            if (c.IsFilesNode) { files += c.Files; continue; }
            folders++;
            var (f, d) = Count(c);
            files += f;
            folders += d;
        }
        n.Files = files;
        n.Folders = folders;
        return (files, folders);
    }

    static void Sort(SizeNode n)
    {
        n.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
        foreach (var c in n.Children) if (!c.IsFilesNode) Sort(c);
    }
}
