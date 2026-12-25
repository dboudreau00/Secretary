using System.IO;
using System.Runtime.InteropServices;

namespace Secretary.Core;

sealed record Places(string Profile, string Desktop, string Downloads, string Documents, IReadOnlyList<string> MediaFolders,
  string LocalAppData, IReadOnlyList<string> ShortcutFolders)
{
  static readonly Guid ProfileId = new("5E6C858F-0E22-4760-9AFE-EA3317B67173");
  static readonly Guid DesktopId = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
  static readonly Guid DownloadsId = new("374DE290-123F-4565-9164-39C4925E467B");
  static readonly Guid DocumentsId = new("FDD39AD0-238F-46AF-ADB4-6C85480369C7");
  static readonly Guid PicturesId = new("33E28130-4E1E-4676-835A-98395C3BC3BB");
  static readonly Guid MusicId = new("4BD8D571-6D19-48D3-BE97-422220080E43");
  static readonly Guid VideosId = new("18989B1D-99B5-455B-841C-AB7C74E4DDFC");
  static readonly Guid LocalAppDataId = new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091");
  static readonly Guid RoamingAppDataId = new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D");
  static readonly Guid StartMenuId = new("625B53C3-AB48-4EC1-BA1F-A1EF4146FC19");
  static readonly Guid CommonStartMenuId = new("A4115719-D62E-491D-AA7C-E74B8BE3B067");
  static readonly Guid PublicDesktopId = new("C4AA340D-F20F-4863-AFEF-F87EF2E6BA25");

  public string InstallersFolder => Path.Combine(Downloads, "Installers");
  public string DuplicatesFolder => Path.Combine(Downloads, "Duplicates");
  public string SettingsFolder => Path.Combine(LocalAppData, "Secretary");
  public string HistoryFolder => Path.Combine(LocalAppData, "Secretary", "History");

  public static Places Of(DesktopUser user)
  {
    string Find(Guid folder) => Lookup(folder, user) ?? "";
    string profile = Lookup(ProfileId, user) ?? throw new DirectoryNotFoundException("The user profile folder was not found.");
    string Within(Guid folder, string name) => Lookup(folder, user) ?? Path.Combine(profile, name);

    string desktop = Within(DesktopId, "Desktop");
    return new Places(profile, desktop, Within(DownloadsId, "Downloads"), Within(DocumentsId, "Documents"),
      new[] { Within(PicturesId, "Pictures"), Within(MusicId, "Music"), Within(VideosId, "Videos") },
      Within(LocalAppDataId, @"AppData\Local"),
      new[] { desktop, Find(PublicDesktopId), Find(StartMenuId), Find(CommonStartMenuId),
        Path.Combine(Within(RoamingAppDataId, @"AppData\Roaming"), @"Microsoft\Internet Explorer\Quick Launch") });
  }

  // Folders whose own files count as loose.
  public IReadOnlyList<string> LandingFolders()
  {
    var found = new List<string> { Desktop, Downloads, Documents };
    found.AddRange(MediaFolders);
    found.Add(Profile);
    if (Directory.Exists(Profile)) found.AddRange(Directory.EnumerateDirectories(Profile, "OneDrive*"));
    return found.Select(folder => folder.TrimEnd('\\'))
      .Distinct(StringComparer.OrdinalIgnoreCase)
      .Select(folder => folder.EndsWith(":", StringComparison.Ordinal) ? folder + '\\' : folder)
      .Where(Directory.Exists).ToList();
  }

  public string Shorten(string path)
  {
    string root = Profile.TrimEnd('\\') + '\\';
    return path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? path.Substring(root.Length) : path;
  }

  static string? Lookup(Guid folder, DesktopUser user)
  {
    int result = Native.SHGetKnownFolderPath(folder, 0, user.Token, out IntPtr text);
    try { return result == 0 ? Marshal.PtrToStringUni(text) : null; }
    finally { Marshal.FreeCoTaskMem(text); }
  }
}
