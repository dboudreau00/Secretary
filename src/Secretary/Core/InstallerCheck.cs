using System.Diagnostics;
using System.IO;
using System.Text;

namespace Secretary.Core;

// Tells a setup program from a program that simply runs. Reads the file, never starts it.
static class InstallerCheck
{
  const int HeaderLength = 4096;
  const int SectionLimit = 4 * 1024 * 1024;

  static readonly byte[][] Markers = new[] { "Nullsoft.NSIS", "JR.Inno.Setup", "InstallShield", "InstallAware", "Setup Factory", "7zS.sfx" }
    .Select(Encoding.ASCII.GetBytes).ToArray();
  static readonly byte[] SquirrelMarker = Encoding.Unicode.GetBytes("SquirrelTemp");

  public static bool IsInstaller(string path)
  {
    string name = Path.GetFileNameWithoutExtension(path);
    if (FileKinds.IsUninstallerName(name)) return false;
    if (FileKinds.IsInstallerName(name)) return true;
    try { return DescribesInstaller(path) || ContainsInstallerEngine(path); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
  }

  static bool DescribesInstaller(string path)
  {
    var info = FileVersionInfo.GetVersionInfo(path);
    return new[] { info.FileDescription, info.ProductName, info.InternalName, info.OriginalFilename }
      .Any(text => !string.IsNullOrEmpty(text) && FileKinds.IsInstallerName(text));
  }

  static bool ContainsInstallerEngine(string path)
  {
    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    byte[] header = Read(stream, 0, HeaderLength);
    if (header.Length < 64 || header[0] != 'M' || header[1] != 'Z') return false;

    int signature = BitConverter.ToInt32(header, 60);
    if (signature < 0 || signature + 24 > header.Length || BitConverter.ToInt32(header, signature) != 0x4550) return false;
    int sectionCount = BitConverter.ToUInt16(header, signature + 6);
    int table = signature + 24 + BitConverter.ToUInt16(header, signature + 20);

    for (int section = table; sectionCount > 0 && section + 40 <= header.Length; section += 40, sectionCount--)
    {
      string name = Encoding.ASCII.GetString(header, section, 8).TrimEnd('\0');
      if (name == ".wixburn") return true;
      if (name is not (".rsrc" or ".rdata")) continue;
      uint size = BitConverter.ToUInt32(header, section + 16), offset = BitConverter.ToUInt32(header, section + 20);
      byte[] content = Read(stream, offset, (int)Math.Min(size, SectionLimit));
      if (name == ".rsrc" ? Markers.Any(marker => Contains(content, marker)) : Contains(content, SquirrelMarker)) return true;
    }
    return false;
  }

  static byte[] Read(Stream stream, long offset, int count)
  {
    if (offset >= stream.Length) return Array.Empty<byte>();
    stream.Position = offset;
    var data = new byte[Math.Min(count, stream.Length - offset)];
    int total = 0, read;
    while (total < data.Length && (read = stream.Read(data, total, data.Length - total)) > 0) total += read;
    return data;
  }

  static bool Contains(byte[] data, byte[] marker)
  {
    int last = data.Length - marker.Length;
    for (int start = Array.IndexOf(data, marker[0]); start >= 0 && start <= last; start = Array.IndexOf(data, marker[0], start + 1))
    {
      int matched = 1;
      while (matched < marker.Length && data[start + matched] == marker[matched]) matched++;
      if (matched == marker.Length) return true;
    }
    return false;
  }
}
