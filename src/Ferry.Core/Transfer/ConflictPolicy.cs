namespace Ferry.Core.Transfer;

/// <summary>What to do when the target file already exists.</summary>
public enum ConflictAction { Ask, Overwrite, Skip, Rename, Resume }
