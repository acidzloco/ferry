using Android.Content;
using Android.OS;
using Android.Provider;
using Ferry.Core.Storage;
using Ferry.Mobile;
using Ferry.Mobile.Services;
using Microsoft.Win32.SafeHandles;
using AUri = Android.Net.Uri;

namespace Ferry.Android.Platform;

/// <summary>Share → Ferry: turns the other app's intent into <see cref="SharedFile"/>s. Any app can send this intent, so
/// only content: streams of other apps are taken, and nothing is sent until the owner picks a device.</summary>
public static class IncomingShare
{
    public static void Open(Intent? intent)
    {
        if (intent?.Action is not (Intent.ActionSend or Intent.ActionSendMultiple)) return;
        if ((intent.Flags & ActivityFlags.LaunchedFromHistory) != 0) return; // reopened from Recents: it was handled then
        List<AUri> uris;
        try { uris = Streams(intent); }
        catch (Java.Lang.RuntimeException) { uris = []; } // extras that can't be unpacked
        var resolver = global::Android.App.Application.Context.ContentResolver!;
        // Names and sizes come from the other app: never on the UI thread.
        _ = Task.Run(() =>
        {
            List<SharedFile> files = [.. uris.Where(u => SharedFiles.MayRead(u.Scheme, u.Authority)).Select(u => Describe(resolver, u))];
            Avalonia.Threading.Dispatcher.UIThread.Post(() => MobileApp.Receive(files));
        });
    }

    private static List<AUri> Streams(Intent intent)
    {
        var found = new List<AUri>();
#pragma warning disable CA1422, CS0618 // the typed getters are Android 13+ only
        if (intent.Action == Intent.ActionSendMultiple)
        {
            if (intent.GetParcelableArrayListExtra(Intent.ExtraStream) is { } list) found.AddRange(list.OfType<AUri>());
        }
        else if (intent.GetParcelableExtra(Intent.ExtraStream) is AUri one) found.Add(one);
#pragma warning restore CA1422, CS0618
        if (found.Count == 0 && intent.ClipData is { } clip)
            for (var i = 0; i < clip.ItemCount; i++)
                if (clip.GetItemAt(i)?.Uri is { } u) found.Add(u);
        return found;
    }

    private static SharedFile Describe(ContentResolver resolver, AUri uri)
    {
        string? name = null;
        try
        {
            using var c = resolver.Query(uri, [IOpenableColumns.DisplayName], null, null, null);
            if (c != null && c.MoveToFirst() && c.ColumnCount > 0 && !c.IsNull(0)) name = c.GetString(0);
        }
        catch (Java.Lang.RuntimeException) { /* the name is a nicety */ }
        return new SharedFile(name ?? uri.LastPathSegment ?? "file", SizeOf(resolver, uri), () => Read(resolver, uri));
    }

    /// <summary>The size of the stream itself; null for a pipe (the size an app only claims can be wrong).</summary>
    private static long? SizeOf(ContentResolver resolver, AUri uri)
    {
        try
        {
            using var pfd = resolver.OpenFileDescriptor(uri, "r");
            var size = pfd?.StatSize ?? -1;
            pfd?.Close();
            return size >= 0 ? size : null;
        }
        catch (Exception e) when (e is Java.Lang.Throwable) { return 0; } // the upload opens it again and says why
    }

    private static Stream Read(ContentResolver resolver, AUri uri)
    {
        ParcelFileDescriptor? pfd;
        try { pfd = resolver.OpenFileDescriptor(uri, "r"); }
        catch (Java.Lang.SecurityException e) { throw new UnauthorizedAccessException(e.Message); }
        catch (Java.IO.FileNotFoundException e) { throw new FileNotFoundException(e.Message); }
        catch (Java.Lang.RuntimeException e) { throw new IOException(e.Message); }
        if (pfd == null) throw new FileNotFoundException("No such file.");
        var file = new FileStream(new SafeFileHandle(new IntPtr(pfd.Fd), ownsHandle: false), FileAccess.Read, 1);
        return new CloseAfterStream(file, () =>
        {
            try { pfd.CheckError(); }
            catch (Java.IO.IOException e) { throw new IOException("The app that shared the file reported an error: " + e.Message); }
            finally
            {
                pfd.Close();
                pfd.Dispose();
            }
        });
    }
}
