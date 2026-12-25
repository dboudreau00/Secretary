using System.Text.RegularExpressions;

namespace Secretary.Core;

enum FileKind : byte { Documents, Installers, Pictures, Media, Archives, Programs, DiskImages, Other }

static class FileKinds
{
  public const int Count = 8;

  static readonly string[] Labels =
    { "Documents", "Installers", "Pictures", "Video and audio", "Archives", "Programs", "Disk images", "Everything else" };

  static readonly Dictionary<ulong, FileKind> ByExtension = Build(
    (FileKind.Documents, @"pdf xps oxps doc docx docm dot dotx dotm rtf odt ott wps wpd pages xls xlsx xlsm xlsb xlt xltx xltm
      ods csv tsv numbers ppt pptx pptm pps ppsx pot potx odp txt md markdown epub mobi azw azw3 fb2 djvu vsd vsdx drawio
      eml msg one onepkg tex htm html mht mhtml chm"),
    (FileKind.Installers, @"msi msix msixbundle appx appxbundle appinstaller msp msu apk aab xapk deb rpm dmg pkg appimage snap
      flatpak ipa"),
    (FileKind.Pictures, @"jpg jpeg jpe png gif bmp tif tiff webp heic heif avif svg ico psd psb ai eps raw cr2 cr3 nef arw dng orf
      rw2 raf xcf kra icns cur jxl tga exr hdr dds"),
    (FileKind.Media, @"mp4 mkv avi mov wmv flv webm m4v mpg mpeg m2ts mts 3gp vob ogv mp3 wav flac aac ogg oga opus m4a m4b wma
      aiff aif alac ape mid midi"),
    (FileKind.Archives, "zip zipx 7z rar tar gz tgz bz2 tbz tbz2 xz txz zst lz lz4 lzma cab ace arj nupkg whl crate gem cpio"),
    (FileKind.Programs, @"exe com scr dll sys ocx cpl drv efi mui winmd node so dylib a lib o obj pdb ilk exp class jar aar pyc pyd
      wasm rlib rmeta msc tlb xpi vsix crx dex elf ko asar"),
    (FileKind.DiskImages, @"iso img vhd vhdx avhdx vmdk vdi qcow qcow2 vmem vmsn vmss vmrs wim esd swm ova hdd hds sparseimage nrg
      mds cue wbfs rvz gcm cso chd nsp xci cia"));

  static readonly ulong ExeHash = Hash("exe"), SysHash = Hash("sys");
  static readonly HashSet<string> MemoryFiles = new(StringComparer.OrdinalIgnoreCase) { "pagefile", "swapfile", "hiberfil" };

  static readonly Regex InstallerName = new(@"(?i:setup(?!\s*api)|installer|installation|redist|bootstrapper)|(?<![a-z])(?i:install)(?![a-z])",
    RegexOptions.CultureInvariant | RegexOptions.Compiled);

  static readonly Regex UninstallerName = new("uninst|unins0", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

  public static string Label(FileKind kind) => Labels[(int)kind];

  public static unsafe FileKind Of(string name)
  {
    fixed (char* start = name) return Of(start, name.Length);
  }

  public static unsafe FileKind Of(char* name, int length)
  {
    int dot = length - 1;
    while (dot >= 0 && name[dot] != '.') dot--;
    if (dot < 0 || dot == length - 1) return FileKind.Other;

    ulong hash = Hash(name + dot + 1, length - dot - 1);
    if (!ByExtension.TryGetValue(hash, out var kind)) return FileKind.Other;
    if (hash == ExeHash && IsInstallerName(new string(name, 0, dot))) return FileKind.Installers;
    return hash == SysHash && MemoryFiles.Contains(new string(name, 0, dot)) ? FileKind.Other : kind;
  }

  public static bool IsInstallerName(string text) => InstallerName.IsMatch(text) && !UninstallerName.IsMatch(text);

  public static bool IsUninstallerName(string text) => UninstallerName.IsMatch(text);

  static Dictionary<ulong, FileKind> Build(params (FileKind Kind, string Extensions)[] groups)
  {
    var map = new Dictionary<ulong, FileKind>();
    foreach (var (kind, extensions) in groups)
      foreach (string extension in extensions.Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        map.Add(Hash(extension), kind);
    return map;
  }

  static unsafe ulong Hash(string text)
  {
    fixed (char* start = text) return Hash(start, text.Length);
  }

  // 64-bit FNV-1a over lower-cased ASCII. Lets the scanner sort millions of files without creating strings.
  static unsafe ulong Hash(char* text, int length)
  {
    ulong hash = 14695981039346656037;
    for (int position = 0; position < length; position++)
    {
      char letter = text[position];
      if (letter is >= 'A' and <= 'Z') letter = (char)(letter + 32);
      hash = (hash ^ letter) * 1099511628211;
    }
    return hash;
  }
}
