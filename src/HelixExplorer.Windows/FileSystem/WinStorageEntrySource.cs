using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Storage;
using Microsoft.Win32.SafeHandles;

namespace HelixExplorer.Windows.FileSystem;

/// <summary>
/// Reads folders with FileIdBothDirectoryInfo, which returns each item's file ID and link type alongside its
/// size. The usual .NET enumeration would need to open every file to recognise hard links.
/// </summary>
public sealed class WinStorageEntrySource : IStorageEntrySource
{
    private const int BufferSize = 64 * 1024;

    // Field offsets in FILE_ID_BOTH_DIR_INFO.
    private const int EndOfFileOffset = 40;
    private const int AttributesOffset = 56;
    private const int NameLengthOffset = 60;
    private const int ReparseTagOffset = 64;
    private const int FileIdOffset = 96;
    private const int NameOffset = 104;

    // Set on tags whose item stands in for another path: symbolic links and junctions, not cloud placeholders.
    private const uint NameSurrogateBit = 0x20000000;

    [ThreadStatic]
    private static byte[]? _buffer;

    public void ReadDirectory(string path, List<StorageEntry> entries, CancellationToken cancellationToken)
    {
        using var handle = Native.CreateFile(
            ToExtendedPath(path),
            Native.FileListDirectory,
            FileShare.ReadWrite | FileShare.Delete,
            0,
            FileMode.Open,
            Native.BackupSemantics,
            0);
        if (handle.IsInvalid)
            throw CreateError(Marshal.GetLastPInvokeError());

        var trustIdentity = HasReliableFileIds(path);
        var buffer = _buffer ??= GC.AllocateUninitializedArray<byte>(BufferSize);
        var isFirstRead = true;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Native.GetFileInformationByHandleEx(handle, Native.FileIdBothDirectoryInfo, buffer, buffer.Length))
            {
                var error = Marshal.GetLastPInvokeError();
                if (error == Native.NoMoreFiles)
                    return;

                if (isFirstRead && error is Native.InvalidFunction or Native.NotSupported or Native.InvalidParameter)
                {
                    ReadWithoutIdentity(path, entries, cancellationToken);
                    return;
                }

                throw CreateError(error);
            }

            isFirstRead = false;
            AppendEntries(buffer, entries, trustIdentity);
        }
    }

    private static void AppendEntries(ReadOnlySpan<byte> buffer, List<StorageEntry> entries, bool trustIdentity)
    {
        while (true)
        {
            var nameLength = BinaryPrimitives.ReadInt32LittleEndian(buffer[NameLengthOffset..]);
            var name = MemoryMarshal.Cast<byte, char>(buffer.Slice(NameOffset, nameLength));
            if (name is not "." and not "..")
            {
                var attributes = (FileAttributes)BinaryPrimitives.ReadInt32LittleEndian(buffer[AttributesOffset..]);
                var isLink = (attributes & FileAttributes.ReparsePoint) != 0
                    && (BinaryPrimitives.ReadUInt32LittleEndian(buffer[ReparseTagOffset..]) & NameSurrogateBit) != 0;
                var fileId = BinaryPrimitives.ReadUInt64LittleEndian(buffer[FileIdOffset..]);
                // Links are not followed, so a scan never leaves its volume and the volume part can stay constant.
                StorageItemIdentity? identity = trustIdentity && fileId is not 0 and not ulong.MaxValue
                    ? new StorageItemIdentity(0, fileId)
                    : null;

                entries.Add(new StorageEntry(
                    name.ToString(),
                    (attributes & FileAttributes.Directory) != 0,
                    BinaryPrimitives.ReadInt64LittleEndian(buffer[EndOfFileOffset..]),
                    isLink,
                    identity));
            }

            var next = BinaryPrimitives.ReadInt32LittleEndian(buffer);
            if (next == 0)
                return;
            buffer = buffer[next..];
        }
    }

    // Some network and removable file systems do not implement FileIdBothDirectoryInfo.
    private static void ReadWithoutIdentity(string path, List<StorageEntry> entries, CancellationToken cancellationToken)
    {
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
        foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isLink = (info.Attributes & FileAttributes.ReparsePoint) != 0 && info.LinkTarget is not null;
            entries.Add(new StorageEntry(
                info.Name,
                (info.Attributes & FileAttributes.Directory) != 0,
                info is FileInfo file ? file.Length : 0,
                isLink));
        }
    }

    // One share can expose several server volumes, so equal IDs there do not prove that two items are the same.
    private static bool HasReliableFileIds(string path)
    {
        if (NetworkPath.IsUnc(path) || Path.GetPathRoot(path) is not { Length: > 0 } root)
            return false;

        return Native.GetDriveType(root) != Native.RemoteDrive;
    }

    private static string ToExtendedPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path;

        return path.StartsWith(@"\\", StringComparison.Ordinal)
            ? string.Concat(@"\\?\UNC\", path.AsSpan(2))
            : @"\\?\" + path;
    }

    private static Exception CreateError(int error)
    {
        var message = new Win32Exception(error).Message;
        return error == Native.AccessDenied
            ? new UnauthorizedAccessException(message)
            : new IOException(message, unchecked((int)0x80070000) | error);
    }

    private static class Native
    {
        internal const uint FileListDirectory = 0x0001;
        internal const uint BackupSemantics = 0x02000000;
        internal const int FileIdBothDirectoryInfo = 10;
        internal const uint RemoteDrive = 4;

        internal const int InvalidFunction = 1;
        internal const int AccessDenied = 5;
        internal const int NoMoreFiles = 18;
        internal const int NotSupported = 50;
        internal const int InvalidParameter = 87;

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern SafeFileHandle CreateFile(
            string path, uint access, FileShare share, nint security, FileMode mode, uint flags, nint template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetFileInformationByHandleEx(
            SafeFileHandle handle, int informationClass, [Out] byte[] buffer, int bufferSize);

        [DllImport("kernel32.dll", EntryPoint = "GetDriveTypeW", CharSet = CharSet.Unicode)]
        internal static extern uint GetDriveType(string root);
    }
}
