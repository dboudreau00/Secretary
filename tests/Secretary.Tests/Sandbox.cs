using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Secretary.Core;

namespace Secretary.Tests;

// A made-up profile in a temp folder. No test touches the real one.
sealed class Sandbox : IDisposable
{
  public Sandbox()
  {
    Root = Path.Combine(Path.GetTempPath(), "Secretary.Tests", Guid.NewGuid().ToString("N").Substring(0, 12));
    string profile = Path.Combine(Root, "sam");
    string In(string name) => Directory.CreateDirectory(Path.Combine(profile, name)).FullName;
    Places = new Places(profile, In("Desktop"), In("Downloads"), In("Documents"), new[] { In("Pictures"), In("Music"), In("Videos") },
      In(@"AppData\Local"), new[] { In("Desktop"), In("StartMenu") });
  }

  public string Root { get; }
  public Places Places { get; }

  public string PathOf(string relative) => Path.Combine(Places.Profile, relative);

  public string Write(string relative, string content = "content")
  {
    string path = PathOf(relative);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, content);
    return path;
  }

  public string WriteBytes(string relative, byte[] content)
  {
    string path = Write(relative);
    File.WriteAllBytes(path, content);
    return path;
  }

  public History History() => Core.History.Load(Places.HistoryFolder);

  public Plan Plan() => new Planner(Places, History(), Shortcuts.Targets(Places.ShortcutFolders)).PlanLooseFiles();

  public (History History, Run Run) Organize()
  {
    var history = History();
    var plan = new Planner(Places, history, Shortcuts.Targets(Places.ShortcutFolders)).PlanLooseFiles();
    var run = history.Begin(plan.Moves);
    Mover.Execute(run, CancellationToken.None);
    return (history, run);
  }

  public SortedDictionary<string, string> Snapshot()
  {
    var files = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (string file in Directory.EnumerateFiles(Places.Profile, "*", SearchOption.AllDirectories))
      if (!file.StartsWith(Places.LocalAppData, StringComparison.OrdinalIgnoreCase)) files[Places.Shorten(file)] = File.ReadAllText(file);
    return files;
  }

  public void Dispose()
  {
    foreach (string file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
    Directory.Delete(Root, recursive: true);
  }
}

static class Shell
{
  // The same interface Explorer uses. WScript.Shell cannot store names outside the ANSI code page.
  public static void CreateShortcut(string shortcut, string target)
  {
    var link = (IShellLink)new ShellLink();
    link.SetPath(target);
    ((IPersistFile)link).Save(shortcut, true);
    Marshal.FinalReleaseComObject(link);
  }

  [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
  class ShellLink;

  [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IShellLink
  {
    void GetPath(IntPtr file, int size, IntPtr data, uint flags);
    void GetIDList(out IntPtr list);
    void SetIDList(IntPtr list);
    void GetDescription(IntPtr name, int size);
    void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
    void GetWorkingDirectory(IntPtr folder, int size);
    void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
    void GetArguments(IntPtr arguments, int size);
    void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
    void GetHotkey(out short hotkey);
    void SetHotkey(short hotkey);
    void GetShowCmd(out int command);
    void SetShowCmd(int command);
    void GetIconLocation(IntPtr path, int size, out int index);
    void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
    void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
    void Resolve(IntPtr window, uint flags);
    void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
  }

  public static void Command(string arguments)
  {
    using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c " + arguments)
    { UseShellExecute = false, CreateNoWindow = true })!;
    process.WaitForExit();
    if (process.ExitCode != 0) throw new InvalidOperationException($"cmd /c {arguments} exited with {process.ExitCode}");
  }
}
