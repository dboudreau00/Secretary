using System.IO;
using System.Runtime.InteropServices;

namespace Secretary.Core;

// A drive of this PC with something in it: an internal disk, an external one, a stick or a memory card.
sealed record LocalDrive(string Root, string Label, long Capacity, long Free, bool IsRemovable, uint Serial)
{
  public string Letter => Root.TrimEnd('\\');

  // A letter can come back with another stick behind it, or with the same one newly formatted.
  public bool IsSameVolume(LocalDrive other) =>
    string.Equals(Root, other.Root, StringComparison.OrdinalIgnoreCase) && Serial == other.Serial && Capacity == other.Capacity;

  // Asks every drive, and a sleeping disk takes seconds to answer, so call it off the interface thread.
  public static IReadOnlyList<LocalDrive> List()
  {
    var found = new List<LocalDrive>();
    foreach (var drive in DriveInfo.GetDrives().Where(drive => drive.DriveType is DriveType.Fixed or DriveType.Removable))
    {
      try
      {
        if (!drive.IsReady) continue;
        found.Add(new LocalDrive(drive.Name, drive.VolumeLabel, drive.TotalSize, drive.TotalFreeSpace,
          drive.DriveType == DriveType.Removable || DriveNative.IsExternal(drive.Name), DriveNative.SerialOf(drive.Name)));
      }
      catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Pulled out while it was asked.
    }
    return found;
  }
}

// What Windows tells every window when a drive comes or goes.
static class DriveChange
{
  public const int Message = 0x0219; // WM_DEVICECHANGE
  const int Arrived = 0x8000, Removed = 0x8004, IsVolume = 2;
  const int TypeOffset = 4, LettersOffset = 12;

  // False when the message is not about a drive. Lists the drives that are gone.
  public static bool TryRead(IntPtr change, IntPtr about, out IReadOnlyList<string> gone)
  {
    gone = Array.Empty<string>();
    if ((long)change is not (Arrived or Removed) || about == IntPtr.Zero || Marshal.ReadInt32(about, TypeOffset) != IsVolume) return false;
    int letters = Marshal.ReadInt32(about, LettersOffset);
    if ((long)change == Removed) gone = Enumerable.Range(0, 26).Where(letter => (letters >> letter & 1) != 0).Select(letter => (char)('A' + letter) + @":\").ToList();
    return true;
  }
}

static class DriveNative
{
  const uint FailCriticalErrors = 0x0001;
  const uint StorageQueryProperty = 0x002D1400;
  // STORAGE_PROPERTY_QUERY for the standard descriptor of the device is all zeros. The bus is in STORAGE_DEVICE_DESCRIPTOR.
  const int QuerySize = 12, DescriptorSize = 1024, BusOffset = 28;
  const int FireWire = 4, Usb = 7;

  // An empty card reader must give an error, not a Windows message box.
  public static void FailQuietly() => SetErrorMode(GetErrorMode() | FailCriticalErrors);

  public static uint SerialOf(string root) =>
    GetVolumeInformation(root, IntPtr.Zero, 0, out uint serial, out _, out _, IntPtr.Zero, 0) ? serial : 0;

  // Windows calls an external disk fixed, as it does an internal one. Only the way it is connected tells them apart.
  public static bool IsExternal(string root)
  {
    using var volume = Native.CreateFile(@"\\.\" + root.TrimEnd('\\'), 0, Native.ShareAll, IntPtr.Zero, Native.OpenExisting, 0, IntPtr.Zero);
    var descriptor = new byte[DescriptorSize];
    return !volume.IsInvalid
      && DeviceIoControl(volume, StorageQueryProperty, new byte[QuerySize], QuerySize, descriptor, DescriptorSize, out int length, IntPtr.Zero)
      && length >= BusOffset + sizeof(int) && BitConverter.ToInt32(descriptor, BusOffset) is FireWire or Usb;
  }

  [DllImport("kernel32.dll")]
  static extern uint GetErrorMode();

  [DllImport("kernel32.dll")]
  static extern uint SetErrorMode(uint mode);

  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetVolumeInformationW")]
  [return: MarshalAs(UnmanagedType.Bool)]
  static extern bool GetVolumeInformation(string root, IntPtr label, int labelSize, out uint serial, out uint longestName, out uint flags, IntPtr system, int systemSize);

  [DllImport("kernel32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle device, uint code, byte[] input, int inputSize,
    [Out] byte[] output, int outputSize, out int returned, IntPtr overlapped);
}
