using System.Runtime.InteropServices;

namespace HelixExplorer.MacOS;

internal static class MacObjectiveC
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private static readonly nint Foundation = NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");
    private static readonly nint AppKit = NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");

    [DllImport(ObjC, EntryPoint = "objc_getClass")]
    private static extern nint Class(string name);
    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern nint Selector(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send0(nint receiver, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send1(nint receiver, nint sel, nint arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint SendString(nint receiver, nint sel, string arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern byte SendTrash(nint receiver, nint sel, nint url, out nint result, out nint error);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send2(nint receiver, nint sel, nint first, nint second);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern double SendDouble(nint receiver, nint sel);

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "pthread_main_np")]
    private static extern int IsMainThread();

    internal static nint SharedApplicationIfMainThread() => IsMainThread() == 0 ? 0 : Send(GetClass("NSApplication"), "sharedApplication");

    internal static nint GetClass(string name)
    {
        GC.KeepAlive(Foundation);
        GC.KeepAlive(AppKit);
        return Class(name);
    }

    internal static nint Send(nint receiver, string sel) => Send0(receiver, Selector(sel));
    internal static nint Send(nint receiver, string sel, nint arg) => Send1(receiver, Selector(sel), arg);
    internal static nint String(string value) => SendString(GetClass("NSString"), Selector("stringWithUTF8String:"), value);
    internal static string? ToString(nint value) => value == 0 ? null : Marshal.PtrToStringUTF8(Send(value, "UTF8String"));
    internal static nint ToPng(nint bitmap) => Send2(bitmap, Selector("representationUsingType:properties:"), 4, Send(GetClass("NSDictionary"), "dictionary"));
    internal static double Double(nint receiver, string sel) => SendDouble(receiver, Selector(sel));

    internal static T WithPool<T>(Func<T> action)
    {
        var pool = Send(Send(GetClass("NSAutoreleasePool"), "alloc"), "init");
        try { return action(); }
        finally { Send(pool, "drain"); }
    }

    internal static string Trash(string path) => WithPool(() =>
    {
        var manager = Send(GetClass("NSFileManager"), "defaultManager");
        var url = Send(GetClass("NSURL"), "fileURLWithPath:", String(path));
        if (SendTrash(manager, Selector("trashItemAtURL:resultingItemURL:error:"), url, out var result, out _) == 0 || result == 0)
            throw new IOException("The system could not move the item to Trash.");
        return ToString(Send(result, "path")) ?? throw new IOException("Trash returned no item path.");
    });
}
