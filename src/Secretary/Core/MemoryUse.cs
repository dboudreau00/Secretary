using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Secretary.Core;

// One running process: the memory only it uses, and the session it runs in.
sealed record ProcessMemory(uint Id, uint Session, string File, long Private);

// What the program's own file says about itself.
sealed record ProgramFile(string Path, string Product, string Description, string Company);

enum MemoryKind { Program, Windows, Shared }

// Closable is the part held by processes the user started, which closing the program gives back. A machine is a virtual one.
sealed record MemoryEntry(MemoryKind Kind, string Name, string Note, long Size, int Processes = 0, long Closable = 0, bool IsMachine = false);

// The entries add up to InUse, InUse and Free to Usable, and Usable and Reserved to Installed.
sealed record MemoryUse(long Installed, long Usable, long InUse, IReadOnlyList<MemoryEntry> Entries)
{
  public long Free => Usable - InUse;
  public long Reserved => Installed - Usable;

  static readonly HashSet<string> WindowsWithoutFile = new(StringComparer.OrdinalIgnoreCase) { "System", "Registry", "Secure System", "Memory Compression" };
  // Part of Windows, but what they use is up to what somebody runs in them.
  static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase) { "powershell.exe", "powershell_ise.exe", "cscript.exe", "wscript.exe" };

  // Run inside other programs: there is nothing of theirs the user could close.
  static readonly HashSet<string> RunByOthers = new(StringComparer.OrdinalIgnoreCase) { "msedgewebview2.exe" };

  // Null when Windows does not answer.
  public static MemoryUse? Read()
  {
    int size = Marshal.SizeOf<PcNative.PerformanceInformation>();
    if (!PcNative.GetPerformanceInfo(out var now, size)) return null;
    var processes = ReadProcesses();
    if (processes.Count == 0) return null;
    long page = (long)now.PageSize, usable = (long)now.PhysicalTotal * page;
    if (!PcNative.GetPhysicallyInstalledSystemMemory(out long installed)) installed = 0;
    using var self = Process.GetCurrentProcess();
    return Of(Math.Max(usable, installed * 1024), usable, (long)now.PhysicalAvailable * page, (long)now.KernelNonpaged * page,
      processes, FileReader(), Environment.GetFolderPath(Environment.SpecialFolder.Windows), (uint)self.SessionId, (uint)self.Id);
  }

  internal static MemoryUse Of(long installed, long usable, long available, long kernel, IReadOnlyList<ProcessMemory> processes,
    Func<ProcessMemory, ProgramFile?> fileOf, string windowsFolder, uint session, uint self)
  {
    var entries = new List<MemoryEntry>();
    long windows = 0;
    int windowsProcesses = 0;
    var programs = new List<(string Name, string Company, string Description, ProcessMemory Process)>();
    foreach (var process in processes)
    {
      var file = fileOf(process);
      if (process.File.Equals("Memory Compression", StringComparison.OrdinalIgnoreCase) && file is null)
        entries.Add(new MemoryEntry(MemoryKind.Windows, "Compressed memory", "Data not used lately, squeezed to save room", process.Private));
      else if (IsWindows(process, file, windowsFolder)) (windows, windowsProcesses) = (windows + process.Private, windowsProcesses + 1);
      else if (IsMachine(process, file))
        entries.Add(new MemoryEntry(MemoryKind.Program, process.File.EndsWith("WSL", StringComparison.OrdinalIgnoreCase) ? "Linux (WSL)" : "Virtual machine", "Memory given to a virtual machine", process.Private, 1, process.Private, true));
      else programs.Add((NameOf(process, file), file?.Company ?? "", file?.Description ?? "", process));
    }
    if (windowsProcesses > 0) entries.Add(new MemoryEntry(MemoryKind.Windows, "Windows", "Desktop and services", windows, windowsProcesses));

    entries.AddRange(programs.GroupBy(program => program.Name, StringComparer.OrdinalIgnoreCase).Select(group =>
    {
      var main = group.OrderByDescending(program => program.Process.Private).First();
      var note = new[] { main.Description, main.Company }.Where(text => text.Length > 0 && !text.Equals(main.Name, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase);
      return new MemoryEntry(MemoryKind.Program, main.Name, string.Join(", ", note), group.Sum(program => program.Process.Private), group.Count(),
        group.Any(program => program.Process.Id == self) ? 0 : group.Where(program => program.Process.Session == session && !RunByOthers.Contains(program.Process.File)).Sum(program => program.Process.Private));
    }));

    // The totals and the processes are read a moment apart, so one can overtake the other by a little.
    long owned = entries.Sum(entry => entry.Size);
    long inUse = Math.Max(owned, usable - Math.Min(available, usable));
    usable = Math.Max(usable, inUse);
    kernel = Math.Min(kernel, inUse - owned);
    entries.Add(new MemoryEntry(MemoryKind.Windows, "Core and drivers", "Windows parts that must stay loaded", kernel));
    entries.Add(new MemoryEntry(MemoryKind.Shared, "Shared", "Cannot be tied to one program", inUse - owned - kernel));
    return new MemoryUse(Math.Max(installed, usable), usable, inUse, entries.Where(entry => entry.Size > 0).OrderByDescending(entry => entry.Size).ToList());
  }

  static bool IsWindows(ProcessMemory process, ProgramFile? file, string windowsFolder) => file is null
    ? WindowsWithoutFile.Contains(process.File)
    : !Hosts.Contains(process.File) && IsMicrosoft(file) && file.Path.StartsWith(windowsFolder.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);

  // Windows runs the memory of a virtual machine as a process without a file.
  static bool IsMachine(ProcessMemory process, ProgramFile? file) => file is null && process.File.StartsWith("vmmem", StringComparison.OrdinalIgnoreCase);

  static bool IsMicrosoft(ProgramFile file) => file.Company.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase);

  // The product brings the parts of one program together. Microsoft gives Word and Excel the same product, so there the description does.
  static string NameOf(ProcessMemory process, ProgramFile? file)
  {
    string plain = process.File.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? process.File.Substring(0, process.File.Length - 4) : process.File;
    if (file is null) return plain;
    var names = IsMicrosoft(file) ? new[] { file.Description, file.Product } : new[] { file.Product, file.Description };
    // Parts of Windows that state no name of their own give the name of the whole system.
    return names.FirstOrDefault(name => name.Length > 0 && !(name.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) && name.EndsWith("Operating System", StringComparison.OrdinalIgnoreCase))) ?? plain;
  }

  static unsafe List<ProcessMemory> ReadProcesses()
  {
    int size = 1024 * 1024;
    for (int attempt = 0; attempt < 8; attempt++)
    {
      var buffer = new byte[size];
      fixed (byte* start = buffer)
      {
        int status = PcNative.NtQuerySystemInformation(PcNative.SystemProcessInformation, (IntPtr)start, size, out int needed);
        if (status == 0) return ParseProcesses(buffer, Math.Min(needed, size), (long)start, IntPtr.Size);
        if (status != PcNative.StatusInfoLengthMismatch) break;
        size = Math.Min(64 * 1024 * 1024, Math.Max(needed, size) + 256 * 1024);
      }
    }
    return new List<ProcessMemory>();
  }

  // A chain of SYSTEM_PROCESS_INFORMATION. The names lie in the same buffer, which started at the given address.
  internal static List<ProcessMemory> ParseProcesses(byte[] buffer, int length, long address, int pointer)
  {
    const int PrivateOffset = 8, NameOffset = 56;
    int idOffset = NameOffset + 3 * pointer, sessionOffset = idOffset + 2 * pointer + 4;
    var found = new List<ProcessMemory>();
    for (long at = 0; at >= 0 && at + sessionOffset + 4 <= length;)
    {
      int entry = (int)at;
      uint id = BitConverter.ToUInt32(buffer, entry + idOffset);
      int nameLength = BitConverter.ToUInt16(buffer, entry + NameOffset);
      long nameStart = (pointer == 8 ? BitConverter.ToInt64(buffer, entry + NameOffset + 8) : BitConverter.ToUInt32(buffer, entry + NameOffset + 4)) - address;
      string name = nameStart >= 0 && nameStart <= length - nameLength ? Smbios.Readable(Encoding.Unicode.GetString(buffer, (int)nameStart, nameLength)) : "";
      // Process 0 stands for the processor doing nothing.
      if (id != 0) found.Add(new ProcessMemory(id, BitConverter.ToUInt32(buffer, entry + sessionOffset), name.Length > 0 ? name : "Unnamed program", Math.Max(0, BitConverter.ToInt64(buffer, entry + PrivateOffset))));
      uint next = BitConverter.ToUInt32(buffer, entry);
      if (next == 0) break;
      at += next;
    }
    return found;
  }

  static Func<ProcessMemory, ProgramFile?> FileReader()
  {
    var known = new Dictionary<string, ProgramFile>(StringComparer.OrdinalIgnoreCase);
    var drives = DriveDevices();
    return process =>
    {
      // The number may belong to another process by now, so the name has to fit.
      if ((PathOf(process.Id) ?? LetterPath(DevicePathOf(process.Id), drives)) is not { } path || !Path.GetFileName(path).Equals(process.File, StringComparison.OrdinalIgnoreCase)) return null;
      return known.TryGetValue(path, out var file) ? file : known[path] = Describe(path);
    };
  }

  static string? PathOf(uint id)
  {
    IntPtr process = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, id);
    if (process == IntPtr.Zero) return null;
    try
    {
      var path = new char[32 * 1024];
      int length = path.Length;
      return PcNative.QueryFullProcessImageName(process, 0, path, ref length) ? new string(path, 0, length) : null;
    }
    finally { Native.CloseHandle(process); }
  }

  // For processes that may not be opened, such as those of other accounts and of security programs.
  static unsafe string DevicePathOf(uint id)
  {
    var path = new char[16 * 1024];
    fixed (char* start = path)
    {
      var question = new PcNative.ProcessIdInformation { ProcessId = (IntPtr)id, MaximumLength = (ushort)(path.Length * sizeof(char)), Name = (IntPtr)start };
      int status = PcNative.NtQuerySystemInformation(PcNative.SystemProcessIdInformation, ref question, Marshal.SizeOf<PcNative.ProcessIdInformation>(), IntPtr.Zero);
      return status == 0 ? new string(path, 0, Math.Min(question.Length / sizeof(char), path.Length)) : "";
    }
  }

  static List<(string Letter, string Device)> DriveDevices()
  {
    var devices = new List<(string, string)>();
    var target = new char[1024];
    foreach (string root in Environment.GetLogicalDrives())
      if (PcNative.QueryDosDevice(root.TrimEnd('\\'), target, target.Length) > 0)
        devices.Add((root.TrimEnd('\\'), new string(target, 0, Math.Max(0, Array.IndexOf(target, '\0')))));
    return devices;
  }

  // Null for a file on no drive of this PC, such as one on the network.
  internal static string? LetterPath(string devicePath, IEnumerable<(string Letter, string Device)> drives) => drives
    .Where(drive => drive.Device.Length > 0 && devicePath.StartsWith(drive.Device + '\\', StringComparison.OrdinalIgnoreCase))
    .Select(drive => drive.Letter + devicePath.Substring(drive.Device.Length)).FirstOrDefault();

  static ProgramFile Describe(string path)
  {
    const uint DriveRemote = 4;
    var nothing = new ProgramFile(path, "", "", "");
    // A program started from another PC is not opened over the network for its name.
    if (path.Length < 3 || path[1] != ':' || Native.GetDriveType(path.Substring(0, 3)) == DriveRemote) return nothing;
    try
    {
      var info = FileVersionInfo.GetVersionInfo(path);
      return new ProgramFile(path, Smbios.Readable(info.ProductName), Smbios.Readable(info.FileDescription), Smbios.Readable(info.CompanyName));
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return nothing; }
  }
}
