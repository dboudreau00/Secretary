namespace Secretary.Core;

sealed record PlannedMove(string Source, string Target, long Size, long LastWrite, bool IsInstaller);

// A move asked for by name: a copy to set aside, or a file to put in a folder of its shelf.
sealed record WantedMove(string Source, string Folder, string Name, bool IsInstaller, long Size, long LastWrite);

sealed record SkippedFile(string Path, SkipReason Reason);

sealed class Plan
{
  public List<PlannedMove> Moves { get; } = new();
  public List<SkippedFile> Skipped { get; } = new();
}

enum SkipReason
{
  InUse, Downloading, CloudOnly, Empty, IsLink, HasShortcut, PutBack, NotInstaller, InProject, PathTooLong, NotLocalDrive, Denied, Gone, Changed
}

static class SkipReasons
{
  public static string Text(SkipReason reason) => reason switch
  {
    SkipReason.InUse => "Open in another program",
    SkipReason.Downloading => "Still downloading",
    SkipReason.CloudOnly => "Stored only in the cloud",
    SkipReason.Empty => "Empty file",
    SkipReason.IsLink => "A link to another file",
    SkipReason.HasShortcut => "A shortcut opens it from here",
    SkipReason.PutBack => "You put it back here",
    SkipReason.NotInstaller => "A program, not an installer",
    SkipReason.InProject => "Part of a project",
    SkipReason.PathTooLong => "Its new path would be too long",
    SkipReason.NotLocalDrive => "Its new folder is not on a local drive",
    SkipReason.Denied => "Windows denied access",
    SkipReason.Gone => "No longer where it was",
    SkipReason.Changed => "Changed since it was found",
    _ => throw new ArgumentOutOfRangeException(nameof(reason)),
  };
}
