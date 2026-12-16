using System.Globalization;
using Ferry.App.Services;

namespace Ferry.App.ViewModels;

public sealed class FileEntryViewModel(string name, string fullPath, bool isDirectory, long size, DateTimeOffset? modified)
{
    public string Name { get; } = name;
    public string FullPath { get; } = fullPath;
    public bool IsDirectory { get; } = isDirectory;
    public long Size { get; } = size;
    public DateTimeOffset? Modified { get; } = modified;
    public string SizeText => IsDirectory ? "" : Format.Bytes(Size);
    public string ModifiedText => Modified?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "";
    /// <summary>FluentAvalonia symbol name.</summary>
    public string Icon => IsDirectory ? "Folder" : "Document";
    /// <summary>A PS5/PS4 package (shown in violet).</summary>
    public bool IsPackage => !IsDirectory && Name.EndsWith(".pkg", StringComparison.OrdinalIgnoreCase);
    public bool IsPlainFile => !IsDirectory && !IsPackage;
}
