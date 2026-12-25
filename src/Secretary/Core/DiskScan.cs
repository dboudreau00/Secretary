using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Secretary.Core;

// The size of everything on one drive. Reads only.
sealed class DiskScan
{
  const int LargestFilesKept = 300;

  readonly Largest<LargeFile> largest = new(LargestFilesKept);
  readonly bool isNtfs, readsTable, isMeasured;

  public DiskScan(string root)
  {
    var drive = new DriveInfo(root);
    Capacity = drive.TotalSize;
    Free = drive.TotalFreeSpace;
    isNtfs = string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
    // The file table is read raw, by this elevated program. That is only for the disks built into the PC:
    // what is on a stick or a USB disk is left to Windows to read.
    readsTable = isNtfs && drive.DriveType == DriveType.Fixed && !DriveNative.IsExternal(root);
    Root = new FolderNode(root, null);
  }

  // Stands in for a drive in tests.
  internal DiskScan(FolderNode root, long capacity, long free, IEnumerable<LargeFile> files)
  {
    (Root, Capacity, Free, isMeasured) = (root, capacity, free, true);
    foreach (var file in files) largest.Offer(file.Size, file);
  }

  public FolderNode Root { get; }
  public long Capacity { get; }
  public long Free { get; }
  public long Used => Capacity - Free;
  // Used space that belongs to no file: the file table itself, folder indexes, journals.
  public long Reserved => Math.Max(0, Used - Root.Size);
  public bool IsFinished { get; private set; }
  public IReadOnlyList<LargeFile> LargestFiles() => largest.Snapshot();

  public void Run(CancellationToken cancel)
  {
    DriveNative.FailQuietly();
    if (!isMeasured && (!readsTable || !NtfsTable.TryRead(@"\\.\" + Root.Name.TrimEnd('\\'), Root, largest, cancel)))
    {
      BackupPrivilege.Enable();
      new FolderWalk(Root, largest, isNtfs).Run(cancel);
      if (Root.IsUnreadable) throw new IOException("Windows could not open the drive.");
    }
    IsFinished = !cancel.IsCancellationRequested;
  }
}

// Lets an elevated process list folders that its account has no permission for.
static class BackupPrivilege
{
  public static bool Enable()
  {
    if (!Native.OpenProcessToken(System.Diagnostics.Process.GetCurrentProcess().Handle,
      Native.TokenAdjustPrivileges | Native.TokenQuery, out SafeAccessTokenHandle token)) return false;
    using (token)
    {
      if (!Native.LookupPrivilegeValue(null, "SeBackupPrivilege", out var luid)) return false;
      var state = new Native.TokenPrivileges { Count = 1, Luid = luid, Attributes = Native.PrivilegeEnabled };
      return Native.AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero)
        && Marshal.GetLastWin32Error() != Native.ErrorNotAllAssigned;
    }
  }
}
