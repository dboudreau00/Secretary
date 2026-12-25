using System.Runtime.InteropServices;

namespace Secretary.Core;

// What the This PC screen asks Windows. Everything here only reads.
static class PcNative
{
  public const uint RawSmbios = 0x52534D42;

  [DllImport("kernel32.dll", SetLastError = true)]
  public static extern uint GetSystemFirmwareTable(uint provider, uint table, [Out] byte[]? buffer, uint size);

  [DllImport("kernel32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool GetPhysicallyInstalledSystemMemory(out long kilobytes);

  [StructLayout(LayoutKind.Sequential)]
  public struct PerformanceInformation
  {
    public int Size;
    public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
    public uint HandleCount, ProcessCount, ThreadCount;
  }

  [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "K32GetPerformanceInfo")]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool GetPerformanceInfo(out PerformanceInformation information, int size);

  public const int SystemProcessInformation = 5;
  public const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

  [DllImport("ntdll.dll")]
  public static extern int NtQuerySystemInformation(int informationClass, IntPtr buffer, int size, out int needed);

  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "QueryFullProcessImageNameW")]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool QueryFullProcessImageName(IntPtr process, uint flags, [Out] char[] path, ref int length);

  // The process number goes in, and its file comes out as \Device\HarddiskVolume3\... Needs no access to the process.
  public const int SystemProcessIdInformation = 88;

  [StructLayout(LayoutKind.Sequential)]
  public struct ProcessIdInformation
  {
    public IntPtr ProcessId;
    public ushort Length, MaximumLength;
    public IntPtr Name;
  }

  [DllImport("ntdll.dll")]
  public static extern int NtQuerySystemInformation(int informationClass, ref ProcessIdInformation information, int size, IntPtr needed);

  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "QueryDosDeviceW")]
  public static extern uint QueryDosDevice(string drive, [Out] char[] target, int length);

  public const uint PresentFromEnumerator = 0x00000101;

  [StructLayout(LayoutKind.Sequential)]
  public struct PropertyKey
  {
    public Guid Category;
    public uint Id;
    public PropertyKey(string category, uint id) => (Category, Id) = (new Guid(category), id);
  }

  [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_ID_List_SizeW")]
  public static extern int GetDeviceListSize(out int length, string filter, uint flags);

  [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_ID_ListW")]
  public static extern int GetDeviceList(string filter, [Out] char[] buffer, int length, uint flags);

  [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Locate_DevNodeW")]
  public static extern int LocateDevice(out uint node, string id, uint flags);

  [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Parent")]
  public static extern int GetParent(out uint parent, uint node, uint flags);

  [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Child")]
  public static extern int GetChild(out uint child, uint node, uint flags);

  [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Sibling")]
  public static extern int GetSibling(out uint sibling, uint node, uint flags);

  [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW")]
  public static extern int GetDeviceProperty(uint node, ref PropertyKey key, out uint type, [Out] byte[] buffer, ref int size, uint flags);
}
