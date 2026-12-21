using System.Security.Cryptography;
using System.Text;
using Android.App;
using Android.Content;
using Android.OS.Storage;
using Android.Provider;
using Ferry.Core.Storage;
using Ferry.Mobile.Services;
using AEnvironment = Android.OS.Environment;
using AUri = Android.Net.Uri;

namespace Ferry.Android.Platform;

/// <summary>Granted folders (Storage Access Framework, persisted grants) and All-files access.</summary>
public sealed class AndroidStorageAccess : IStorageAccess
{
    private const ActivityFlags ReadWrite = ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission;
    private readonly Context _context;
    private readonly ContentResolver _resolver;
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public AndroidStorageAccess(Context context)
    {
        _context = context;
        _resolver = context.ContentResolver!;
        Documents = new AndroidSafDocuments(_resolver);
        MainActivity.Resumed += () => Changed?.Invoke(); // back from the picker, system settings or the All-files page
        // An SD card in or out: its folders leave or come back (PhoneStorage leaves out a folder whose top can't be found).
        if (OperatingSystem.IsAndroidVersionAtLeast(30)
            && context.GetSystemService(Context.StorageService) is StorageManager sm
            && context.MainExecutor is { } main)
            sm.RegisterStorageVolumeCallback(main, new VolumeCallback(() => Changed?.Invoke()));
    }

    private sealed class VolumeCallback(Action changed) : StorageManager.StorageVolumeCallback
    {
        public override void OnStateChanged(StorageVolume volume) => changed();
    }

    public ISafDocuments Documents { get; }

    public event Action? Changed;

    public async Task<GrantedTree?> PickTreeAsync()
    {
        var intent = new Intent(Intent.ActionOpenDocumentTree);
        intent.AddFlags(ReadWrite | ActivityFlags.GrantPersistableUriPermission | ActivityFlags.GrantPrefixUriPermission);
        var (result, data) = await MainActivity.StartForResultAsync(intent);
        if (result != Result.Ok || data?.Data is not { } uri) return null;
        try
        {
            _resolver.TakePersistableUriPermission(uri, ReadWrite);
        }
        catch (Java.Lang.SecurityException)
        {
            return null; // the provider doesn't offer a lasting grant
        }
        var tree = Tree(uri);
        Changed?.Invoke();
        return tree;
    }

    public IReadOnlyList<GrantedTree> PersistedTrees()
    {
        var list = new List<GrantedTree>();
        foreach (var p in _resolver.PersistedUriPermissions)
            if (p.IsReadPermission && p.IsWritePermission && p.Uri is { } uri && DocumentsContract.IsTreeUri(uri))
                list.Add(Tree(uri));
        return list;
    }

    public void Forget(GrantedTree tree)
    {
        try { _resolver.ReleasePersistableUriPermission(AUri.Parse(tree.Uri)!, ReadWrite); }
        catch (Java.Lang.SecurityException) { /* already gone */ }
        Changed?.Invoke();
    }

    public bool AllFilesGranted => OperatingSystem.IsAndroidVersionAtLeast(30) && AEnvironment.IsExternalStorageManager;

    public void RequestAllFiles()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(30) || MainActivity.Current is not { } activity) return;
        var pkg = AUri.Parse("package:" + _context.PackageName);
        var intent = new Intent(Settings.ActionManageAppAllFilesAccessPermission, pkg);
        if (intent.ResolveActivity(_context.PackageManager!) == null) intent = new Intent(Settings.ActionManageAllFilesAccessPermission);
        activity.RunOnUiThread(() => activity.StartActivity(intent));
    }

    public IReadOnlyList<(string Path, string Name)> DiskRoots()
    {
        var roots = new List<(string, string)> { ("/storage/emulated/0", "Phone storage") };
        if (OperatingSystem.IsAndroidVersionAtLeast(30) && _context.GetSystemService(Context.StorageService) is StorageManager sm)
            foreach (var v in sm.StorageVolumes)
                if (v.IsRemovable && v.State == AEnvironment.MediaMounted && v.Directory?.AbsolutePath is { } path)
                    roots.Add((path, roots.Count == 1 ? "SD card" : "SD card " + roots.Count));
        return roots;
    }

    private GrantedTree Tree(AUri uri)
    {
        var text = uri.ToString()!;
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8];
        string? name;
        lock (_gate) _names.TryGetValue(key, out name);
        if (name == null)
        {
            try { name = Documents.Root(text).Name; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { name = null; }
            name ??= Uri.UnescapeDataString(uri.LastPathSegment ?? "Folder").Split(':').Last() is { Length: > 0 } n ? n : "Folder";
            lock (_gate) _names[key] = name;
        }
        return new GrantedTree(key, text, name);
    }
}
