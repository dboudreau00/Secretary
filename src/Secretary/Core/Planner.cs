using System.IO;
using System.Runtime.InteropServices;

namespace Secretary.Core;

// Decides what may move and where. Changes nothing.
sealed class Planner
{
  const int LongestPath = 259;
  internal const FileAttributes CloudOnly = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;
  const int OpenAttempts = 4;

  static readonly string[] PartialSuffixes = { ".part", ".partial", ".crdownload", ".download", ".opdownload", ".aria2", ".!ut", ".!qB" };

  readonly Places places;
  readonly History history;
  readonly HashSet<string> shortcutTargets;
  readonly HashSet<string> claimedTargets = new(StringComparer.OrdinalIgnoreCase);
  readonly Dictionary<string, bool> isLocalByFolder = new(StringComparer.OrdinalIgnoreCase);

  public Planner(Places places, History history, HashSet<string> shortcutTargets)
  {
    this.places = places;
    this.history = history;
    this.shortcutTargets = shortcutTargets;
  }

  // The loose files, and those of any folder the user asked to look at. One planner, so no two get the same new name.
  public Plan PlanLooseFiles(IEnumerable<string>? more = null)
  {
    var plan = new Plan();
    foreach (string folder in places.LandingFolders().Concat(more ?? Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase))
      AddFolder(folder, plan);
    return plan;
  }

  public Plan PlanFolder(string folder)
  {
    var plan = new Plan();
    AddFolder(folder, plan);
    return plan;
  }

  // Moves that were asked for one by one. Each file is looked at again first: it may have changed since it was listed.
  public Plan PlanMoves(IEnumerable<WantedMove> wanted)
  {
    var plan = new Plan();
    var folders = new Dictionary<string, Dictionary<string, FileEntry>>(StringComparer.OrdinalIgnoreCase);
    foreach (var move in wanted)
    {
      if (string.Equals(Path.Combine(move.Folder, move.Name), move.Source, StringComparison.OrdinalIgnoreCase)) continue;
      string folder = Path.GetDirectoryName(move.Source)!;
      if (!folders.TryGetValue(folder, out var entries))
        folders[folder] = entries = ReadFiles(folder).GroupBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
          .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

      SkipReason? reason = !entries.TryGetValue(Path.GetFileName(move.Source), out var file) ? SkipReason.Gone
        : file.IsLink ? SkipReason.IsLink
        : (file.Attributes & CloudOnly) != 0 ? SkipReason.CloudOnly
        : file.Size != move.Size || file.LastWrite != move.LastWrite ? SkipReason.Changed
        : shortcutTargets.Contains(move.Source) ? SkipReason.HasShortcut
        : history.WasPutBack(move.Source, file.Size, file.LastWrite) ? SkipReason.PutBack
        : WhyNotOpen(move.Source);

      string? target = null;
      if (reason is null) (target, reason) = ChooseTarget(move.Folder, move.Name);
      if (reason is { } skipped) plan.Skipped.Add(new SkippedFile(move.Source, skipped));
      else plan.Moves.Add(new PlannedMove(move.Source, target!, move.Size, move.LastWrite, move.IsInstaller));
    }
    return plan;
  }

  void AddFolder(string folder, Plan plan)
  {
    var files = ReadFiles(folder);
    var names = new HashSet<string>(files.Select(file => file.Name), StringComparer.OrdinalIgnoreCase);
    bool isProject = Directory.Exists(Path.Combine(folder, ".git"));

    foreach (var file in files.OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase))
    {
      if (IsIgnored(file)) continue;
      string path = Path.Combine(folder, file.Name);
      var shelf = Shelves.For(file.Name, places);
      if (shelf is null && !Shelves.IsProgram(file.Name)) continue;

      var reason = WhyNotTouch(path, file, names, isProject);
      if (reason is null && shelf is null)
      {
        if (IsThisProgram(path)) continue;
        if (InstallerCheck.IsInstaller(path)) shelf = Shelves.ForWindowsInstaller(places);
        else reason = SkipReason.NotInstaller;
      }
      if (reason is null) reason = WhyNotOpen(path);

      string? target = null;
      if (reason is null) (target, reason) = ChooseTarget(shelf!.Folder, file.Name);
      if (reason is { } skipped) plan.Skipped.Add(new SkippedFile(path, skipped));
      else plan.Moves.Add(new PlannedMove(path, target!, file.Size, file.LastWrite, shelf!.IsInstaller));
    }
  }

  sealed record FileEntry(string Name, FileAttributes Attributes, long Size, long LastWrite, bool IsLink);

  static List<FileEntry> ReadFiles(string folder)
  {
    var files = new List<FileEntry>();
    using var cursor = new DirectoryCursor();
    if (!cursor.Open(folder)) return files;
    while (cursor.MoveNext())
      if (!cursor.IsFolder)
        files.Add(new FileEntry(cursor.Name, cursor.Attributes, cursor.Length, cursor.LastWrite, cursor.IsLink));
    return files;
  }

  static bool IsIgnored(FileEntry file) =>
    (file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || file.Name[0] is '.' or '~' || !PathText.IsOrdinary(file.Name);

  static bool IsThisProgram(string path) =>
    string.Equals(path, System.Reflection.Assembly.GetExecutingAssembly().Location, StringComparison.OrdinalIgnoreCase);

  SkipReason? WhyNotTouch(string path, FileEntry file, HashSet<string> names, bool isProject)
  {
    if (isProject) return SkipReason.InProject;
    if (file.IsLink) return SkipReason.IsLink;
    if ((file.Attributes & CloudOnly) != 0) return SkipReason.CloudOnly;
    if (PartialSuffixes.Any(suffix => names.Contains(file.Name + suffix))) return SkipReason.Downloading;
    if (file.Size == 0) return SkipReason.Empty;
    if (shortcutTargets.Contains(path)) return SkipReason.HasShortcut;
    if (history.WasPutBack(path, file.Size, file.LastWrite)) return SkipReason.PutBack;
    return null;
  }

  // Asks for the file with no sharing, which fails while any program holds it. Asking to write also finds a
  // program that is running. Virus scanners hold new files for a moment, hence the retries.
  static SkipReason? WhyNotOpen(string path)
  {
    uint access = Native.Delete | (Shelves.IsProgram(path) ? Native.FileWriteData : 0);
    for (int attempt = 1; ; attempt++)
    {
      using var file = Native.CreateFile(Native.Extended(path), access, 0, IntPtr.Zero, Native.OpenExisting,
        Native.FlagOpenReparsePoint, IntPtr.Zero);
      if (!file.IsInvalid) return null;
      int error = Marshal.GetLastWin32Error();
      if (error == Native.ErrorAccessDenied && (access & Native.FileWriteData) != 0) access = Native.Delete;
      else if (error is not (Native.ErrorSharingViolation or Native.ErrorLockViolation)) return SkipReason.Denied;
      else if (attempt == OpenAttempts) return SkipReason.InUse;
      else Thread.Sleep(75);
    }
  }

  (string? Target, SkipReason? Reason) ChooseTarget(string folder, string name)
  {
    if (!IsLocal(folder)) return (null, SkipReason.NotLocalDrive);
    string stem = Path.GetFileNameWithoutExtension(name), extension = Path.GetExtension(name);
    string target = Path.Combine(folder, name);
    for (int number = 2; target.Length <= LongestPath; number++)
    {
      if (!Exists(target) && claimedTargets.Add(target)) return (target, null);
      target = Path.Combine(folder, $"{stem} ({number}){extension}");
    }
    return (null, SkipReason.PathTooLong);
  }

  static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

  bool IsLocal(string folder)
  {
    if (!isLocalByFolder.TryGetValue(folder, out bool isLocal))
      isLocalByFolder[folder] = isLocal = Volumes.IsLocal(folder);
    return isLocal;
  }
}
