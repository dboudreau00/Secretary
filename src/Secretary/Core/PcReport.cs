using System.ComponentModel;
using System.IO;

namespace Secretary.Core;

// Everything the This PC screen shows, read in one go. Nothing here changes the PC.
sealed record PcReport(MemoryUse? Memory, IReadOnlyList<MemorySlot> Sticks, SlotReport Slots, bool IsVirtual)
{
  public static PcReport Read()
  {
    var firmware = Smbios.Read();
    return new PcReport(MemoryUse.Read(), firmware.MemorySlots(), PciSlots.Match(firmware.ExpansionSlots(), PciBus.Read()), firmware.IsVirtual);
  }
}

// Windows' own pages. Explorer opens them as the signed-in user, because Secretary runs elevated.
static class WindowsPages
{
  public const string StartupApps = "ms-settings:startupapps";
  public static readonly string TaskManager = Path.Combine(Environment.SystemDirectory, "Taskmgr.exe");

  public static void Open(string page)
  {
    using var user = DesktopUser.Find() ?? throw new Win32Exception("The signed-in user could not be identified.");
    user.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), page);
  }
}
