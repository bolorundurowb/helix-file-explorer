using System.Runtime.InteropServices;

namespace HelixExplorer.MacOS;

internal static class MacBonjour
{
    private const string Lib = "/usr/lib/libSystem.B.dylib";
    private const uint Add = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct PollDescriptor
    {
        public int Descriptor;
        public short Events;
        public short ReturnedEvents;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void BrowseCallback(nint reference, uint flags, uint index, int error,
        nint name, nint type, nint domain, nint context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ResolveCallback(nint reference, uint flags, uint index, int error,
        nint fullName, nint host, ushort port, ushort txtLength, nint txt, nint context);

    [DllImport(Lib, EntryPoint = "DNSServiceBrowse")]
    private static extern int Browse(out nint reference, uint flags, uint index, string type, string? domain,
        BrowseCallback callback, nint context);

    [DllImport(Lib, EntryPoint = "DNSServiceResolve")]
    private static extern int Resolve(out nint reference, uint flags, uint index, string name, string type,
        string domain, ResolveCallback callback, nint context);

    [DllImport(Lib, EntryPoint = "DNSServiceRefSockFD")]
    private static extern int Socket(nint reference);

    [DllImport(Lib, EntryPoint = "DNSServiceProcessResult")]
    private static extern int Process(nint reference);

    [DllImport(Lib, EntryPoint = "DNSServiceRefDeallocate")]
    private static extern void Release(nint reference);

    [DllImport(Lib, EntryPoint = "poll", SetLastError = true)]
    private static extern int Poll(ref PollDescriptor descriptor, uint count, int timeout);

    private sealed record Service(string Name, string Type, string Domain, uint Index);

    internal static async Task<(IReadOnlyList<(string Host, int Port, string Name)> Servers, bool Success)> DiscoverAsync(CancellationToken ct)
    {
        var (services, success) = await Task.Run(() => BrowseServices(ct), ct).ConfigureAwait(false);
        var selected = services.Take(16);
        var results = await Task.WhenAll(selected.Select(service => Task.Run(() => ResolveService(service, ct), ct))).ConfigureAwait(false);
        return (results.OfType<(string Host, int Port, string Name)>().DistinctBy(server => (server.Host, server.Port)).ToArray(), success);
    }

    private static (IReadOnlyList<Service> Services, bool Success) BrowseServices(CancellationToken ct)
    {
        var services = new HashSet<Service>();
        var success = true;
        BrowseCallback callback = (_, flags, index, error, name, type, domain, _) =>
        {
            if (error != 0) { success = false; return; }
            var service = new Service(Marshal.PtrToStringUTF8(name)!, Marshal.PtrToStringUTF8(type)!,
                Marshal.PtrToStringUTF8(domain)!, index);
            if ((flags & Add) != 0) services.Add(service);
            else services.Remove(service);
        };
        if (Browse(out var reference, 0, 0, "_smb._tcp", "local.", callback, 0) != 0)
            return ([], false);
        try
        {
            var completed = Pump(reference, TimeSpan.FromSeconds(3), () => !success, ct);
            return (services.ToArray(), completed && success);
        }
        finally
        {
            Release(reference);
            GC.KeepAlive(callback);
        }
    }

    private static (string Host, int Port, string Name)? ResolveService(Service service, CancellationToken ct)
    {
        (string Host, int Port, string Name)? result = null;
        var finished = false;
        ResolveCallback callback = (_, _, _, error, _, host, port, _, _, _) =>
        {
            finished = true;
            if (error == 0)
            {
                var hostname = Marshal.PtrToStringUTF8(host)?.TrimEnd('.');
                if (!string.IsNullOrEmpty(hostname))
                    result = (hostname, System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(port), service.Name);
            }
        };
        if (Resolve(out var reference, 0, service.Index, service.Name, service.Type, service.Domain, callback, 0) != 0)
            return null;
        try
        {
            Pump(reference, TimeSpan.FromSeconds(2), () => finished, ct);
            return result;
        }
        finally
        {
            Release(reference);
            GC.KeepAlive(callback);
        }
    }

    private static bool Pump(nint reference, TimeSpan duration, Func<bool> done, CancellationToken ct)
    {
        var descriptor = new PollDescriptor { Descriptor = Socket(reference), Events = 1 };
        if (descriptor.Descriptor < 0) return false;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.Elapsed < duration && !done())
        {
            ct.ThrowIfCancellationRequested();
            var result = Poll(ref descriptor, 1, 100);
            if (result < 0) return false;
            if (result > 0 && Process(reference) != 0) return false;
        }
        return true;
    }
}
