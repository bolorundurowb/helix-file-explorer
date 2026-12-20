using System.Runtime.InteropServices;
using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.MacOS;

internal static class MacCopyFile
{
    private const string Lib = "/usr/lib/libSystem.B.dylib";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Callback(int what, int stage, nint state, nint source, nint destination, nint context);

    [DllImport(Lib, EntryPoint = "copyfile_state_alloc")]
    private static extern nint Allocate();
    [DllImport(Lib, EntryPoint = "copyfile_state_free")]
    private static extern int Free(nint state);
    private const uint CopiedBytes = 8; // COPYFILE_STATE_COPIED
    private const int CopyData = 4;     // COPYFILE_COPY_DATA
    private const int Progress = 4;     // COPYFILE_PROGRESS

    [DllImport(Lib, EntryPoint = "copyfile_state_set")]
    private static extern int Set(nint state, uint key, nint value);
    [DllImport(Lib, EntryPoint = "copyfile_state_get")]
    private static extern int Get(nint state, uint key, out long value);

    internal static void Copy(string source, string destination, uint flags, CancellationToken ct,
        IFileOperationControl? control, Action<long>? reportBytes = null)
    {
        var state = Allocate();
        if (state == 0)
            throw new IOException("Could not initialise the native copy operation.");
        Exception? callbackError = null;
        Callback callback = (what, stage, copyState, _, _, _) =>
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                control?.WaitIfPaused(ct);
                if (reportBytes is not null && what == CopyData && stage == Progress
                    && Get(copyState, CopiedBytes, out var bytes) == 0 && bytes >= 0)
                    reportBytes(bytes);
                return 0;
            }
            catch (Exception ex)
            {
                callbackError = ex;
                return 2;
            }
        };
        try
        {
            if (Set(state, 6, Marshal.GetFunctionPointerForDelegate(callback)) != 0)
                throw new IOException("Could not initialise the copy progress callback.");
            var result = MacNative.CopyFile(source, destination, state, flags);
            if (callbackError is not null)
                throw callbackError;
            if (result != 0)
                throw MacNative.Error("Could not copy the item's contents and metadata.");
        }
        finally
        {
            Free(state);
            GC.KeepAlive(callback);
        }
    }
}
