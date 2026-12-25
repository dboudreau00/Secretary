using System.IO;

namespace Secretary.Core;

sealed record Shelf(string Folder, bool IsInstaller);

static class Shelves
{
  static readonly Dictionary<string, string> DocumentFolders = Build(
    ("PDFs", ".pdf .xps .oxps"),
    ("Word documents", ".doc .docx .docm .dot .dotx .dotm .rtf .odt .ott .wps .wpd .pages"),
    ("Spreadsheets", ".xls .xlsx .xlsm .xlsb .xlt .xltx .xltm .ods .csv .tsv .numbers"),
    ("Presentations", ".ppt .pptx .pptm .pps .ppsx .pot .potx .odp"),
    ("Text files", ".txt .md .markdown"),
    ("eBooks", ".epub .mobi .azw .azw3 .fb2 .djvu"),
    ("Diagrams", ".vsd .vsdx .drawio"),
    ("Emails", ".eml .msg"));

  static readonly Dictionary<string, string> InstallerFolders = Build(
    ("", ".msi .msix .msixbundle .appx .appxbundle .appinstaller .msp .msu"),
    ("Android", ".apk .xapk"),
    ("Mac", ".dmg .pkg"),
    ("Linux", ".deb .rpm .appimage"));

  static readonly HashSet<string> ProjectFiles = new(StringComparer.OrdinalIgnoreCase) { "requirements.txt", "CMakeLists.txt" };

  // Names only: an .exe comes back null, because only its content tells an installer from a program.
  public static Shelf? For(string name, Places places)
  {
    string extension = Path.GetExtension(name);
    if (ProjectFiles.Contains(name)) return null;
    if (DocumentFolders.TryGetValue(extension, out string? folder)) return new Shelf(Path.Combine(places.Documents, folder), false);
    if (InstallerFolders.TryGetValue(extension, out folder)) return new Shelf(Path.Combine(places.InstallersFolder, folder), true);
    return null;
  }

  public static Shelf ForWindowsInstaller(Places places) => new(places.InstallersFolder, true);

  public static bool IsProgram(string name) => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

  public static IEnumerable<string> AllFolders(Places places) =>
    DocumentFolders.Values.Distinct().Select(folder => Path.Combine(places.Documents, folder)).Append(places.InstallersFolder);

  static Dictionary<string, string> Build(params (string Folder, string Extensions)[] groups) =>
    groups.SelectMany(group => group.Extensions.Split(' ').Select(extension => (extension, group.Folder)))
      .ToDictionary(pair => pair.extension, pair => pair.Folder, StringComparer.OrdinalIgnoreCase);
}
