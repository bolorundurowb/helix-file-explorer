using System.Security.Cryptography;
using System.Text;
using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.Core.Infrastructure;

internal sealed class ProfileFileLock(string path, string lockName)
{
    public void Execute(Action action)
    {
        if (OperatingSystem.IsWindows())
        {
            var normalized = PathUtilities.GetPathKey(Path.GetFullPath(path));
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
            using var mutex = new Mutex(false, $"Local\\HelixExplorer.{lockName}.{hash}");
            try
            {
                mutex.WaitOne();
            }
            catch (AbandonedMutexException)
            {
                // The interrupted owner released its lock.
            }

            try
            {
                action();
            }
            finally
            {
                mutex.ReleaseMutex();
            }
            return;
        }

        var lockPath = Path.GetFullPath(path) + ".lock";
        Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
        // The lock file remains in place so another writer cannot acquire a replacement inode.
        using var lease = Acquire(lockPath);
        action();
    }

    private static FileStream Acquire(string lockPath)
    {
        var deadline = Environment.TickCount64 + 30_000;
        while (true)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (Environment.TickCount64 < deadline)
            {
                Thread.Sleep(25);
            }
        }
    }
}
