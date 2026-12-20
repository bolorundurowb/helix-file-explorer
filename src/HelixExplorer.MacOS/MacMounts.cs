using System.Runtime.InteropServices;

namespace HelixExplorer.MacOS;

internal static class MacMounts
{
    private const int StatSize = 2168;
    private const int NoWait = 2;

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "getfsstat", SetLastError = true)]
    private static extern int GetFsStat(nint buffer, int bufferSize, int flags);

    internal sealed record Mount(string Root, string Source, string Format, uint Flags, long Total, long Free)
    {
        internal bool IsHidden => (Flags & 0x00100000) != 0;
        internal bool IsNetwork => (Flags & 0x1000) == 0 && Format is "smbfs" or "afpfs" or "nfs" or "webdav";
    }

    internal static IReadOnlyList<Mount> Read()
    {
        var count = GetFsStat(0, 0, NoWait);
        if (count <= 0)
            return [];
        var capacity = checked((count + 8) * StatSize);
        var buffer = Marshal.AllocHGlobal(capacity);
        try
        {
            count = GetFsStat(buffer, capacity, NoWait);
            if (count <= 0) return [];
            var mounts = new List<Mount>(count);
            for (var index = 0; index < Math.Min(count, capacity / StatSize); index++)
            {
                var item = buffer + (index * StatSize);
                var flags = unchecked((uint)Marshal.ReadInt32(item, 64));
                var blockSize = (uint)Marshal.ReadInt32(item);
                mounts.Add(new Mount(
                    Marshal.PtrToStringUTF8(item + 88)!,
                    Marshal.PtrToStringUTF8(item + 1112)!,
                    Marshal.PtrToStringUTF8(item + 72)!,
                    flags,
                    Marshal.ReadInt64(item, 8) * blockSize,
                    Marshal.ReadInt64(item, 24) * blockSize));
            }
            return mounts;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
}
