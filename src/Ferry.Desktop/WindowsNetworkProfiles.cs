using System.Runtime.InteropServices;
using Ferry.Core.Server;

namespace Ferry.Desktop;

/// <summary>
/// Windows' own Public / Private / Domain label per adapter, from the Network List Manager (the same setting as
/// Settings → Network → "Network profile type"). Unknown when Windows can't tell (Ferry then fails closed).
/// </summary>
internal static class WindowsNetworkProfiles
{
    private static readonly Guid NetworkListManager = new("DCB00C01-570F-4A9B-8D69-199FDBA5723B");

    /// <summary>Adapter id ("{GUID}", as NetworkInterface.Id) → profile, for every connected network.</summary>
    public static Dictionary<string, NetworkProfile> Snapshot()
    {
        var result = new Dictionary<string, NetworkProfile>(StringComparer.OrdinalIgnoreCase);
        INetworkListManager? manager = null;
        try
        {
            manager = (INetworkListManager)Activator.CreateInstance(Type.GetTypeFromCLSID(NetworkListManager, throwOnError: true)!)!;
            if (manager.GetNetworkConnections(out var connections) != 0 || connections == null) return result;
            var one = new INetworkConnection[1];
            while (connections.Next(1, one, out var fetched) == 0 && fetched == 1)
            {
                var connection = one[0];
                try
                {
                    if (connection.GetAdapterId(out var adapter) != 0 || connection.GetNetwork(out var network) != 0) continue;
                    try
                    {
                        if (network.GetCategory(out var category) != 0) continue;
                        result[adapter.ToString("B")] = category switch
                        {
                            0 => NetworkProfile.Public,
                            1 => NetworkProfile.Private,
                            2 => NetworkProfile.Domain,
                            _ => NetworkProfile.Unknown,
                        };
                    }
                    finally { Marshal.ReleaseComObject(network); }
                }
                finally { Marshal.ReleaseComObject(connection); }
            }
            Marshal.ReleaseComObject(connections);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or TypeLoadException)
        {
            // Leave the map empty: every adapter is Unknown, so nothing is trusted without TLS.
        }
        finally
        {
            if (manager != null) Marshal.ReleaseComObject(manager);
        }
        return result;
    }

    /// <summary>A lookup for SystemAdapterLookup: one Snapshot per adapter rebuild.</summary>
    public static Func<string, NetworkProfile> Provider()
    {
        Dictionary<string, NetworkProfile>? snapshot = null;
        var taken = DateTime.MinValue;
        return id =>
        {
            if (snapshot == null || DateTime.UtcNow - taken > TimeSpan.FromSeconds(5))
            {
                snapshot = Snapshot();
                taken = DateTime.UtcNow;
            }
            return snapshot.GetValueOrDefault(id, NetworkProfile.Unknown);
        };
    }

    // ---- Network List Manager COM interfaces (netlistmgr.h); methods in vtable order, HRESULTs returned.

    [ComImport, Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkListManager
    {
        [PreserveSig] int GetNetworks(int flags, out object networks);
        [PreserveSig] int GetNetwork(Guid id, out object network);
        [PreserveSig] int GetNetworkConnections(out IEnumNetworkConnections connections);
    }

    [ComImport, Guid("DCB00006-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IEnumNetworkConnections
    {
        [PreserveSig] int NewEnum(out object enumVariant);
        [PreserveSig] int Next(uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0), Out] INetworkConnection[] items, out uint fetched);
    }

    [ComImport, Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkConnection
    {
        [PreserveSig] int GetNetwork(out INetwork network);
        [PreserveSig] int IsConnectedToInternet(out short value);
        [PreserveSig] int IsConnected(out short value);
        [PreserveSig] int GetConnectivity(out int value);
        [PreserveSig] int GetConnectionId(out Guid id);
        [PreserveSig] int GetAdapterId(out Guid id);
    }

    [ComImport, Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetwork
    {
        [PreserveSig] int GetName([MarshalAs(UnmanagedType.BStr)] out string name);
        [PreserveSig] int SetName([MarshalAs(UnmanagedType.BStr)] string name);
        [PreserveSig] int GetDescription([MarshalAs(UnmanagedType.BStr)] out string description);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.BStr)] string description);
        [PreserveSig] int GetNetworkId(out Guid id);
        [PreserveSig] int GetDomainType(out int type);
        [PreserveSig] int GetNetworkConnections(out object connections);
        [PreserveSig] int GetTimeCreatedAndConnected(out uint lowCreated, out uint highCreated, out uint lowConnected, out uint highConnected);
        [PreserveSig] int IsConnectedToInternet(out short value);
        [PreserveSig] int IsConnected(out short value);
        [PreserveSig] int GetConnectivity(out int value);
        [PreserveSig] int GetCategory(out int category);
    }
}
