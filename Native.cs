using System.Runtime.InteropServices;

namespace FileCommander;

static class Native
{
    // ---------- Shell icons ----------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    public const uint SHGFI_ICON = 0x100, SHGFI_SMALLICON = 0x1, SHGFI_USEFILEATTRIBUTES = 0x10, SHGFI_LARGEICON = 0x0;
    public const uint FILE_ATTRIBUTE_DIRECTORY = 0x10, FILE_ATTRIBUTE_NORMAL = 0x80;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    public static extern int StrCmpLogicalW(string a, string b);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    public static extern int SetWindowTheme(IntPtr hWnd, string appName, string idList);

    // ---------- Recycle bin ----------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    public static bool RecycleFiles(IEnumerable<string> paths, IntPtr owner)
    {
        const uint FO_DELETE = 3;
        const ushort FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40;
        var op = new SHFILEOPSTRUCT
        {
            hwnd = owner,
            wFunc = FO_DELETE,
            pFrom = string.Join("\0", paths) + "\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION
        };
        return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
    }

    // ---------- Shell verbs (properties, openas) ----------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public string lpVerb;
        public string lpFile;
        public string lpParameters;
        public string lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        public string lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);

    public static void ShellVerb(IntPtr owner, string path, string verb)
    {
        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            fMask = 0xC, // SEE_MASK_INVOKEIDLIST
            hwnd = owner,
            lpVerb = verb,
            lpFile = path,
            nShow = 1
        };
        ShellExecuteEx(ref info);
    }

    // ---------- ListView state helpers (fast for virtual lists) ----------
    [StructLayout(LayoutKind.Sequential)]
    struct LVITEM
    {
        public uint mask;
        public int iItem;
        public int iSubItem;
        public uint state;
        public uint stateMask;
        public IntPtr pszText;
        public int cchTextMax;
        public int iImage;
        public IntPtr lParam;
        public int iIndent;
        public int iGroupId;
        public uint cColumns;
        public IntPtr puColumns;
        public IntPtr piColFmt;
        public int iGroup;
    }

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref LVITEM lParam);

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    const int LVM_FIRST = 0x1000;
    const int LVM_GETNEXTITEM = LVM_FIRST + 12;
    const int LVM_SCROLL = LVM_FIRST + 20;
    const int LVM_GETTOPINDEX = LVM_FIRST + 39;
    const int LVM_SETITEMSTATE = LVM_FIRST + 43;
    const int LVM_GETITEMSTATE = LVM_FIRST + 44;

    /// <summary>index -1 = all items</summary>
    public static void SetSelected(ListView lv, int index, bool selected)
    {
        var it = new LVITEM { mask = 8, stateMask = 2, state = selected ? 2u : 0u };
        SendMessage(lv.Handle, LVM_SETITEMSTATE, (IntPtr)index, ref it);
    }

    public static void SetFocused(ListView lv, int index)
    {
        var it = new LVITEM { mask = 8, stateMask = 1, state = 1 };
        SendMessage(lv.Handle, LVM_SETITEMSTATE, (IntPtr)index, ref it);
    }

    public static bool IsSelected(ListView lv, int index) =>
        ((long)SendMessage(lv.Handle, LVM_GETITEMSTATE, (IntPtr)index, (IntPtr)2) & 2) != 0;

    public static int GetFocused(ListView lv) =>
        (int)SendMessage(lv.Handle, LVM_GETNEXTITEM, (IntPtr)(-1), (IntPtr)1);

    public static int GetTopIndex(ListView lv) => (int)SendMessage(lv.Handle, LVM_GETTOPINDEX, IntPtr.Zero, IntPtr.Zero);

    public static void ScrollBy(ListView lv, int dy) => SendMessage(lv.Handle, LVM_SCROLL, IntPtr.Zero, (IntPtr)dy);
}
