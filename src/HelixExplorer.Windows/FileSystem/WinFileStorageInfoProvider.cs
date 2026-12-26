using System.ComponentModel;
using System.Runtime.InteropServices;
using HelixExplorer.Core.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace HelixExplorer.Windows.FileSystem;

public sealed class WinFileStorageInfoProvider : IFileStorageInfoProvider
{
    // FILE_ATTRIBUTE_RECALL_ON_OPEN and FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS are missing from FileAttributes.
    private const FileAttributes OnlineOnly = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    private const int FileIdInfoClass = 18;

    public FileStorageInfo? GetStorageInfo(string filePath)
    {
        // Checked before opening because RECALL_ON_OPEN downloads as soon as a handle exists.
        if ((File.GetAttributes(filePath) & OnlineOnly) != 0)
            return new FileStorageInfo(0, 0, 0, IsOnlineOnly: true);

        using var handle = File.OpenHandle(
            filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (!GetFileInformationByHandle(handle, out var info))
        {
            var error = new Win32Exception();
            throw new IOException(error.Message, error);
        }

        // ReFS identifiers need 128 bits. Elsewhere the wide value equals the 64-bit index, so the
        // fallback still recognises one file seen both locally and through a share.
        var fileId = GetFileInformationByHandleEx(handle, FileIdInfoClass, out var wide, Marshal.SizeOf<FileIdInfo>())
            ? new UInt128(wide.IdHigh, wide.IdLow)
            : new UInt128(0, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
        if (fileId == UInt128.Zero || info.NumberOfLinks == 0)
            return null;

        return new FileStorageInfo(info.VolumeSerialNumber, fileId, info.NumberOfLinks, IsOnlineOnly: false);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        public ulong VolumeSerialNumber;
        public ulong IdLow;
        public ulong IdHigh;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle file, int informationClass, out FileIdInfo information, int bufferSize);
}
