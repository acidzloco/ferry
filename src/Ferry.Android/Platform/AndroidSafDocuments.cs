using Android.Content;
using Android.Provider;
using Ferry.Core.Storage;
using Microsoft.Win32.SafeHandles;
using AUri = Android.Net.Uri;

namespace Ferry.Android.Platform;

/// <summary>
/// ISafDocuments over ContentResolver + DocumentsContract. Streams are FileStreams over the provider's file descriptor, so a
/// real file seeks (resume works) and a pipe from a cloud provider doesn't (Ferry restarts from 0). The ParcelFileDescriptor
/// stays open until the stream is closed: the provider sees the real close (cloud folders commit, the media scanner runs)
/// and an error it reports on its side fails the transfer (CheckError) instead of passing as a clean end.
/// </summary>
public sealed class AndroidSafDocuments(ContentResolver resolver) : ISafDocuments
{
    private static readonly string[] Columns =
    [
        DocumentsContract.Document.ColumnDocumentId, DocumentsContract.Document.ColumnDisplayName,
        DocumentsContract.Document.ColumnMimeType, DocumentsContract.Document.ColumnSize,
        DocumentsContract.Document.ColumnLastModified, DocumentsContract.Document.ColumnFlags,
    ];

    // DocumentsContract.Document.FLAG_* values (stable since API 19–24).
    private const int SupportsWrite = 0x2, SupportsDelete = 0x4, SupportsRename = 0x40, SupportsMove = 0x100;

    private static AUri Doc(string tree, string id) => DocumentsContract.BuildDocumentUriUsingTree(AUri.Parse(tree), id)!;

    public SafDoc Root(string treeUri) => Call(() =>
    {
        var id = DocumentsContract.GetTreeDocumentId(AUri.Parse(treeUri)) ?? throw new FileNotFoundException("No such folder.");
        return Single(Doc(treeUri, id));
    });

    public IReadOnlyList<SafDoc> Children(string treeUri, string folderId) => Call(() =>
        Query(DocumentsContract.BuildChildDocumentsUriUsingTree(AUri.Parse(treeUri), folderId)!));

    public SafDoc Create(string treeUri, string parentId, string name, bool folder) => Call(() =>
    {
        // octet-stream keeps the name exactly as given (a typed MIME can make a provider add an extension).
        var mime = folder ? DocumentsContract.Document.MimeTypeDir : "application/octet-stream";
        var made = DocumentsContract.CreateDocument(resolver, Doc(treeUri, parentId), mime, name)
            ?? throw new IOException($"Could not create {name}.");
        return Single(made);
    });

    public Stream Open(string treeUri, string docId, SafOpen mode) => Call(() =>
    {
        var m = mode switch
        {
            SafOpen.Read => "r", SafOpen.Write => "w", SafOpen.Truncate => "wt", SafOpen.Append => "wa", _ => "rw",
        };
        global::Android.OS.ParcelFileDescriptor? pfd;
        try
        {
            pfd = resolver.OpenFileDescriptor(Doc(treeUri, docId), m);
        }
        catch (Exception e) when (mode is SafOpen.ReadWrite or SafOpen.Truncate
            && e is Java.IO.FileNotFoundException or Java.Lang.UnsupportedOperationException or Java.Lang.IllegalArgumentException)
        {
            // "rw" / "wt" not offered (cloud providers): resume restarts from 0, truncate becomes delete + create.
            throw new NotSupportedException($"This folder doesn't offer \"{m}\".");
        }
        if (pfd == null) throw new FileNotFoundException("No such file.");
        var access = mode switch { SafOpen.Read => FileAccess.Read, SafOpen.ReadWrite => FileAccess.ReadWrite, _ => FileAccess.Write };
        var file = new FileStream(new SafeFileHandle(new IntPtr(pfd.Fd), ownsHandle: false), access, 1);
        return new CloseAfterStream(file, () =>
        {
            try
            {
                pfd.CheckError();
            }
            catch (Java.IO.IOException e)
            {
                throw new IOException("The folder's app reported an error: " + e.Message);
            }
            finally
            {
                pfd.Close();
                pfd.Dispose();
            }
        });
    });

    public SafDoc Rename(string treeUri, string docId, string newName) => Call(() =>
    {
        var renamed = DocumentsContract.RenameDocument(resolver, Doc(treeUri, docId), newName);
        return Single(renamed ?? Doc(treeUri, docId)); // the name as the provider made it (it may have changed it)
    });

    public void Delete(string treeUri, string docId) => Call(() =>
    {
        if (!DocumentsContract.DeleteDocument(resolver, Doc(treeUri, docId))) throw new IOException("The phone refused to delete it.");
        return 0;
    });

    public string? Move(string treeUri, string docId, string fromParentId, string toParentId) => Call(() =>
    {
        try
        {
            var moved = DocumentsContract.MoveDocument(resolver, Doc(treeUri, docId), Doc(treeUri, fromParentId), Doc(treeUri, toParentId));
            return moved == null ? null : DocumentsContract.GetDocumentId(moved);
        }
        catch (Java.Lang.UnsupportedOperationException) { return null; }
    });

    private SafDoc Single(AUri uri) => Query(uri).FirstOrDefault() ?? throw new FileNotFoundException("No such file.");

    private List<SafDoc> Query(AUri uri)
    {
        using var c = resolver.Query(uri, Columns, null, null, null) ?? throw new FileNotFoundException("No such folder.");
        var list = new List<SafDoc>(c.Count);
        while (c.MoveToNext())
        {
            var id = c.GetString(0);
            var name = c.GetString(1);
            if (id == null || name == null) continue;
            var flags = c.IsNull(5) ? 0 : c.GetInt(5);
            list.Add(new SafDoc(id, name,
                c.GetString(2) == DocumentsContract.Document.MimeTypeDir,
                c.IsNull(3) ? 0 : c.GetLong(3),
                c.IsNull(4) ? null : DateTimeOffset.FromUnixTimeMilliseconds(c.GetLong(4)).UtcDateTime,
                ((flags & SupportsWrite) != 0 ? SafFlags.Write : 0) | ((flags & SupportsDelete) != 0 ? SafFlags.Delete : 0)
                | ((flags & SupportsRename) != 0 ? SafFlags.Rename : 0) | ((flags & SupportsMove) != 0 ? SafFlags.Move : 0)));
        }
        return list;
    }

    /// <summary>Provider errors as Ferry's: access gone → UnauthorizedAccessException, unknown document → FileNotFoundException.</summary>
    private static T Call<T>(Func<T> f)
    {
        try
        {
            return f();
        }
        catch (Java.Lang.SecurityException)
        {
            throw new UnauthorizedAccessException("Access to the folder was removed.");
        }
        catch (Java.IO.FileNotFoundException)
        {
            throw new FileNotFoundException("No such file.");
        }
        catch (Java.Lang.IllegalArgumentException)
        {
            // Providers say "unknown document" / "not a child of the tree" this way.
            throw new FileNotFoundException("No such file.");
        }
        catch (Java.Lang.IllegalStateException e)
        {
            throw new IOException("The phone's storage failed: " + e.GetType().Name + ".");
        }
    }
}
