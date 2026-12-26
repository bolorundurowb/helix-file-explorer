using System.Runtime.InteropServices;

namespace HelixExplorer.MacOS;

internal static class MacNative
{
    private const string Lib = "/usr/lib/libSystem.B.dylib";

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    internal struct Stat
    {
        [FieldOffset(0)] public int Device;
        [FieldOffset(4)] public ushort Mode;
        [FieldOffset(6)] public ushort LinkCount;
        [FieldOffset(8)] public ulong Inode;
        [FieldOffset(48)] public long ModifiedSeconds;
        [FieldOffset(56)] public long ModifiedNanoseconds;
        [FieldOffset(80)] public long BirthSeconds;
        [FieldOffset(88)] public long BirthNanoseconds;
        [FieldOffset(96)] public long Size;
        [FieldOffset(116)] public uint Flags;
        public bool IsDirectory => (Mode & 0xf000) == 0x4000;
        public bool IsRegular => (Mode & 0xf000) == 0x8000;
        public bool IsLink => (Mode & 0xf000) == 0xa000;
        public bool IsDataless => (Flags & 0x40000000) != 0;
    }

    [DllImport(Lib, EntryPoint = "lstat", SetLastError = true)]
    internal static extern int LStat(string path, out Stat stat);

    [DllImport(Lib, EntryPoint = "stat", SetLastError = true)]
    internal static extern int FollowStat(string path, out Stat stat);

    [DllImport(Lib, EntryPoint = "pathconf", SetLastError = true)]
    internal static extern long PathConf(string path, int name);

    [DllImport(Lib, EntryPoint = "mkdir", SetLastError = true)]
    internal static extern int Mkdir(string path, uint mode);

    [DllImport(Lib, EntryPoint = "renamex_np", SetLastError = true)]
    internal static extern int RenameExclusive(string source, string destination, uint flags = 4);

    [DllImport(Lib, EntryPoint = "copyfile", SetLastError = true)]
    internal static extern int CopyFile(string source, string destination, nint state, uint flags);

    [DllImport(Lib, EntryPoint = "realpath", SetLastError = true)]
    private static extern nint RealPath(string path, nint buffer);

    [DllImport(Lib, EntryPoint = "free")]
    private static extern void Free(nint buffer);

    [DllImport(Lib, EntryPoint = "geteuid")]
    internal static extern uint GetUserId();

    internal static Stat Read(string path)
        => LStat(path, out var result) == 0 ? result : throw Error("Could not access the item.");

    internal static IOException Error(string message)
        => new(message, Marshal.GetLastPInvokeError());

    internal static string Resolve(string path)
    {
        var buffer = RealPath(path, 0);
        if (buffer == 0)
            throw Error("Could not resolve the path.");
        try { return Marshal.PtrToStringUTF8(buffer)!; }
        finally { Free(buffer); }
    }

    internal static bool Exists(string path) => LStat(path, out _) == 0;

    internal static void Delete(string path)
    {
        var stat = Read(path);
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
        if (parent is null || FollowStat(parent, out var parentStat) != 0 || parentStat.Device != stat.Device)
            throw new IOException("Cannot delete a mounted filesystem.");
        ValidateDeleteTree(path, stat.Device);
        RemoveTree(path, stat.Device);
    }

    private static void ValidateDeleteTree(string path, int device)
    {
        var stat = Read(path);
        if (stat.Device != device)
            throw new IOException("Cannot delete a folder containing a mounted filesystem.");
        if (stat.IsDirectory)
            foreach (var child in Directory.EnumerateFileSystemEntries(path))
                ValidateDeleteTree(child, device);
    }

    private static void RemoveTree(string path, int device)
    {
        var stat = Read(path);
        if (stat.Device != device)
            throw new IOException("Cannot delete a mounted filesystem.");
        if (!stat.IsDirectory)
        {
            File.Delete(path);
            return;
        }

        foreach (var child in Directory.EnumerateFileSystemEntries(path))
            RemoveTree(child, device);
        Directory.Delete(path, recursive: false);
    }
}
