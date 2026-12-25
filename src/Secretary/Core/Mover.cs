using System.IO;
using System.Runtime.InteropServices;

namespace Secretary.Core;

// Moves files and puts them back. Never overwrites and never deletes a file.
static class Mover
{
  public static void Execute(Run run, CancellationToken cancel)
  {
    foreach (var record in run.Records.Where(record => record.State == MoveState.Planned).ToList())
    {
      string? problem = cancel.IsCancellationRequested ? "Secretary was closed first"
        : CreateFolders(Path.GetDirectoryName(record.Move.Target)!, run.MarkFolder) ?? Move(record.Move.Source, record.Move.Target);
      if (problem is null) run.MarkDone(record);
      else run.MarkFailed(record, problem);
    }
  }

  // Returns the records that could not be put back, each with its Problem set.
  public static IReadOnlyList<MoveRecord> Undo(Run run, IEnumerable<MoveRecord> records)
  {
    var stuck = new List<MoveRecord>();
    foreach (var record in records.Where(record => record.State == MoveState.Done).Reverse().ToList())
    {
      record.Problem = CreateFolders(Path.GetDirectoryName(record.Move.Source)!, _ => { }) ?? Move(record.Move.Target, record.Move.Source);
      if (record.Problem is null) run.MarkUndone(record);
      else stuck.Add(record);
    }
    // Only folders this run made, deepest first. Windows refuses to remove one that still holds anything.
    foreach (string folder in run.CreatedFolders.OrderByDescending(folder => folder.Length))
      Native.RemoveDirectory(Native.Extended(folder));
    return stuck;
  }

  static string? CreateFolders(string folder, Action<string> created)
  {
    if (Directory.Exists(folder)) return null;
    if (Path.GetDirectoryName(folder) is { } parent && CreateFolders(parent, created) is { } problem) return problem;
    if (Native.CreateDirectory(Native.Extended(folder), IntPtr.Zero))
    {
      created(folder);
      return null;
    }
    int error = Marshal.GetLastWin32Error();
    return Directory.Exists(folder) ? null
      : error == Native.ErrorAlreadyExists ? $"A file named {Path.GetFileName(folder)} is in the way"
      : Describe(error);
  }

  static string? Move(string source, string target)
  {
    bool isSameVolume = Volumes.AreSame(source, target);
    uint flags = isSameVolume ? 0 : Native.MoveCopyAllowed | Native.MoveWriteThrough;
    if (!Native.MoveFileEx(Native.Extended(source), Native.Extended(target), flags)) return Describe(Marshal.GetLastWin32Error());
    return !isSameVolume && File.Exists(source) ? "Copied, but the original could not be removed" : null;
  }

  static string Describe(int error) => error switch
  {
    Native.ErrorSharingViolation or Native.ErrorLockViolation => "Open in another program",
    Native.ErrorAccessDenied => "Windows denied access",
    Native.ErrorAlreadyExists or Native.ErrorFileExists => "A file with that name is already there",
    Native.ErrorFileNotFound or Native.ErrorPathNotFound => "No longer where it was",
    Native.ErrorDiskFull => "The drive is full",
    _ => new System.ComponentModel.Win32Exception(error).Message,
  };
}
