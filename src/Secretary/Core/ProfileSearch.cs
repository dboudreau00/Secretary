using System.IO;

namespace Secretary.Core;

sealed record FolderFind(string Path, int Documents, int Installers, long Size);

// Finds documents and installers that already sit in a folder of their own, anywhere in the profile.
// Folders that only work as a whole (programs, projects, virtual machines) are passed over.
static class ProfileSearch
{
  internal static readonly HashSet<string> PassedOver = new(StringComparer.OrdinalIgnoreCase)
  {
    "AppData", "node_modules", "venv", "site-packages", "__pycache__", "My Games", "Saved Games", "Outlook Files", "Custom Office Templates",
  };

  static readonly HashSet<string> ProjectMarkers = new(StringComparer.OrdinalIgnoreCase)
  {
    ".git", ".hg", ".svn", ".gitignore", ".vscode", ".idea", ".vs", "package.json", "go.mod", "Cargo.toml", "pyproject.toml", "setup.py",
    "requirements.txt", "CMakeLists.txt", "Makefile", "composer.json", "Gemfile", "pom.xml", "build.gradle", "build.gradle.kts",
    "Dockerfile", "docker-compose.yml", "CLAUDE.md", "AGENTS.md", "node_modules",
  };

  static readonly HashSet<string> WholeFolderExtensions = new(StringComparer.OrdinalIgnoreCase)
  {
    ".sln", ".slnx", ".csproj", ".vbproj", ".fsproj", ".vcxproj", ".dproj", ".uproject", ".xcodeproj", ".vmx", ".vbox", ".vmcx",
  };

  public static List<FolderFind> Run(Places places, CancellationToken cancel)
  {
    var finds = new List<FolderFind>();
    var landing = new HashSet<string>(places.LandingFolders(), StringComparer.OrdinalIgnoreCase);
    var shelves = new HashSet<string>(Shelves.AllFolders(places).Append(places.DuplicatesFolder), StringComparer.OrdinalIgnoreCase);
    var pending = new Stack<string>(landing);
    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    using var cursor = new DirectoryCursor();

    while (pending.Count > 0 && !cancel.IsCancellationRequested)
    {
      string folder = pending.Pop();
      if (!seen.Add(folder) || !cursor.Open(folder)) continue;

      var names = new List<string>();
      var folders = new List<string>();
      int documents = 0, installers = 0;
      long size = 0;
      while (cursor.MoveNext())
      {
        string name = cursor.Name;
        if (!PathText.IsOrdinary(name)) continue;
        names.Add(name);
        if (cursor.IsLink || (cursor.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || name[0] is '.' or '~') continue;
        if (cursor.IsFolder)
        {
          if (!PassedOver.Contains(name)) folders.Add(Path.Combine(folder, name));
          continue;
        }
        bool isInstaller = Shelves.IsProgram(name) ? FileKinds.IsInstallerName(Path.GetFileNameWithoutExtension(name))
          : Shelves.For(name, places) is { IsInstaller: true };
        bool isDocument = !isInstaller && Shelves.For(name, places) is not null;
        if (isInstaller) installers++;
        if (isDocument) documents++;
        if (isInstaller || isDocument) size += cursor.Length;
      }

      bool isLanding = landing.Contains(folder);
      if (isLanding ? names.Contains(".git") : BelongsTogether(names)) continue;
      foreach (string child in folders)
        if (!shelves.Contains(child)) pending.Push(child);
      if (!isLanding && documents + installers > 0) finds.Add(new FolderFind(folder, documents, installers, size));
    }
    return finds.OrderByDescending(find => find.Documents + find.Installers).ThenBy(find => find.Path, StringComparer.OrdinalIgnoreCase).ToList();
  }

  internal static bool BelongsTogether(List<string> names)
  {
    bool hasProgram = false, hasLibrary = false, hasPackage = false, hasCabinet = false;
    foreach (string name in names)
    {
      if (ProjectMarkers.Contains(name)) return true;
      string extension = Path.GetExtension(name);
      if (WholeFolderExtensions.Contains(extension)) return true;
      if (Is(extension, ".exe"))
      {
        if (FileKinds.IsUninstallerName(name)) return true;
        hasProgram = true;
      }
      else if (Is(extension, ".dll")) hasLibrary = true;
      else if (Is(extension, ".msi")) hasPackage = true;
      else if (Is(extension, ".cab")) hasCabinet = true;
    }
    return hasProgram && (hasLibrary || hasCabinet) || hasPackage && hasCabinet;
  }

  static bool Is(string extension, string wanted) => string.Equals(extension, wanted, StringComparison.OrdinalIgnoreCase);
}
