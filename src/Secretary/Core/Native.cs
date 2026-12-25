using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Secretary.Core;

static class Native
{
  public const uint FileListDirectory = 0x0001;
  public const uint FileWriteData = 0x0002;
  public const uint FileReadAttributes = 0x0080;
  public const uint Delete = 0x00010000;
  public const uint Synchronize = 0x00100000;

  public const uint ShareAll = 0x7;
  public const uint OpenExisting = 3;
  public const uint FlagBackupSemantics = 0x02000000;
  public const uint FlagOpenReparsePoint = 0x00200000;

  public const int FileStandardInfoClass = 1;
  public const int FileIdBothDirectoryInfoClass = 10;
  public const int FileFullDirectoryInfoClass = 14;

  public const uint MoveCopyAllowed = 0x2;
  public const uint MoveWriteThrough = 0x8;

  public const int ErrorFileNotFound = 2;
  public const int ErrorPathNotFound = 3;
  public const int ErrorAccessDenied = 5;
  public const int ErrorNotSameDevice = 17;
  public const int ErrorNoMoreFiles = 18;
  public const int ErrorSharingViolation = 32;
  public const int ErrorLockViolation = 33;
  public const int ErrorFileExists = 80;
  public const int ErrorInvalidParameter = 87;
  public const int ErrorDiskFull = 112;
  public const int ErrorInvalidLevel = 124;
  public const int ErrorAlreadyExists = 183;
  public const int ErrorNotAllAssigned = 1300;
  public const int ErrorCloudFileNotAvailable = 362;

  public const uint SearchSystem32 = 0x00000800;

  public static string Extended(string path) =>
    path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
    : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path.Substring(2)
    : @"\\?\" + path;

  public static Win32Exception LastError() => new(Marshal.GetLastWin32Error());

  [DllImport("kernel32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool SetDefaultDllDirectories(uint directoryFlags);

  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
  public static extern SafeFileHandle CreateFile(string fileName, uint access, uint share, IntPtr security,
    uint disposition, uint flags, IntPtr template);

  [DllImport("kernel32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, IntPtr buffer, uint size);

  public const uint GenericRead = 0x80000000;
  public const uint FlagNoBuffering = 0x20000000;

  [DllImport("kernel32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern unsafe bool ReadFile(SafeFileHandle file, byte* buffer, int count, out int read, NativeOverlapped* overlapped);

  [StructLayout(LayoutKind.Sequential)]
  public struct FileStandardInfo
  {
    public long AllocationSize;
    public long EndOfFile;
    public uint NumberOfLinks;
    public byte DeletePending;
    public byte Directory;
  }

  [DllImport("kernel32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out FileStandardInfo info, uint size);

  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "MoveFileExW")]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool MoveFileEx(string existing, string target, uint flags);

  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateDirectoryW")]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool CreateDirectory(string path, IntPtr security);

  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "RemoveDirectoryW")]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool RemoveDirectory(string path);

  public const uint DriveFixed = 3;

  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetDriveTypeW")]
  public static extern uint GetDriveType(string root);

  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetVolumePathNameW")]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool GetVolumePathName(string path, [Out] char[] volume, uint length);

  [DllImport("kernel32.dll", SetLastError = true)]
  public static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

  [DllImport("kernel32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool CloseHandle(IntPtr handle);

  [DllImport("user32.dll")]
  public static extern IntPtr GetShellWindow();

  public const int ShowRestored = 9;

  [DllImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool ShowWindow(IntPtr window, int command);

  [DllImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool SetForegroundWindow(IntPtr window);

  [DllImport("user32.dll", SetLastError = true)]
  public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

  public const uint ProcessQueryLimitedInformation = 0x1000;
  public const uint TokenAssignPrimary = 0x0001;
  public const uint TokenDuplicate = 0x0002;
  public const uint TokenImpersonate = 0x0004;
  public const uint TokenQuery = 0x0008;
  public const uint TokenAdjustPrivileges = 0x0020;
  public const uint TokenAdjustDefault = 0x0080;
  public const uint TokenAdjustSessionId = 0x0100;
  public const int SecurityImpersonation = 2;
  public const int TokenPrimary = 1;
  public const int TokenImpersonation = 2;

  [DllImport("advapi32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);

  [DllImport("advapi32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool DuplicateTokenEx(SafeAccessTokenHandle existing, uint access, IntPtr attributes,
    int impersonationLevel, int tokenType, out SafeAccessTokenHandle duplicate);

  [StructLayout(LayoutKind.Sequential)]
  public struct Luid
  {
    public uint Low;
    public int High;
  }

  [StructLayout(LayoutKind.Sequential)]
  public struct TokenPrivileges
  {
    public uint Count;
    public Luid Luid;
    public uint Attributes;
  }

  public const uint PrivilegeEnabled = 0x2;

  [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "LookupPrivilegeValueW")]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool LookupPrivilegeValue(string? system, string name, out Luid luid);

  [DllImport("advapi32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, [MarshalAs(UnmanagedType.Bool)] bool disableAll,
    ref TokenPrivileges state, uint length, IntPtr previous, IntPtr returnLength);

  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  public struct StartupInfo
  {
    public int Size;
    public string? Reserved;
    public string? Desktop;
    public string? Title;
    public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
    public short ShowWindow;
    public short Reserved2Size;
    public IntPtr Reserved2, StandardInput, StandardOutput, StandardError;
  }

  [StructLayout(LayoutKind.Sequential)]
  public struct ProcessInformation
  {
    public IntPtr Process, Thread;
    public uint ProcessId, ThreadId;
  }

  [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateProcessWithTokenW")]
  [return: MarshalAs(UnmanagedType.Bool)]
  public static extern bool CreateProcessWithToken(SafeAccessTokenHandle token, uint logonFlags, string application,
    [In, Out] char[] commandLine, uint creationFlags, IntPtr environment, string? directory,
    ref StartupInfo startup, out ProcessInformation process);

  [DllImport("shell32.dll")]
  public static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid folder, uint flags,
    SafeAccessTokenHandle token, out IntPtr path);

  [DllImport("dwmapi.dll")]
  public static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
