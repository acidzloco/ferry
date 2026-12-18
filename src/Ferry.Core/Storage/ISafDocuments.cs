namespace Ferry.Core.Storage;

/// <summary>What a document provider allows on one document (Android DocumentsContract flags, plus whether "rw" opens).</summary>
[Flags]
public enum SafFlags { None = 0, Write = 1, Delete = 2, Rename = 4, Move = 8, ReadWrite = 16 }

/// <summary>One document in a granted tree, as the provider reports it.</summary>
public sealed record SafDoc(string Id, string Name, bool IsFolder, long Size, DateTime? ModifiedUtc, SafFlags Flags);

/// <summary>Open modes: "r", "w", "wt", "wa", "rw".</summary>
public enum SafOpen { Read, Write, Truncate, Append, ReadWrite }

/// <summary>
/// The Android storage framework as Ferry needs it (implemented by the Android head over ContentResolver +
/// DocumentsContract; faked in tests). Provider errors: SecurityException/UnauthorizedAccessException when access is gone,
/// FileNotFoundException for an unknown document, NotSupportedException for an open mode the provider doesn't offer.
/// </summary>
public interface ISafDocuments
{
    SafDoc Root(string treeUri);
    IReadOnlyList<SafDoc> Children(string treeUri, string folderId);

    /// <summary>Creates a document; returns it as the provider named it (a provider may rename to avoid a clash).</summary>
    SafDoc Create(string treeUri, string parentId, string name, bool folder);

    Stream Open(string treeUri, string docId, SafOpen mode);

    /// <summary>Returns the document as the provider renamed it (new id; a provider may change the name to avoid a clash).</summary>
    SafDoc Rename(string treeUri, string docId, string newName);

    void Delete(string treeUri, string docId);

    /// <summary>The document's new id, or null when the provider can't move.</summary>
    string? Move(string treeUri, string docId, string fromParentId, string toParentId);
}
