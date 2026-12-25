using System.IO;
using System.Text;

namespace Secretary.Core;

static class Shortcuts
{
  const int HeaderLength = 0x4C, FlagsOffset = 0x14, HasTargetIdList = 0x1, HasLinkInfo = 0x2, HasLocalPath = 0x1, UnicodeHeaderLength = 0x24;
  const long LargestShortcut = 1024 * 1024;
  const int DeepestFolder = 4;

  // Files that a shortcut on the desktop, Start menu or taskbar opens.
  public static HashSet<string> Targets(IEnumerable<string> folders)
  {
    var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (string folder in folders.Where(folder => folder.Length > 0 && Directory.Exists(folder)))
      foreach (string shortcut in Find(folder))
        if (ReadTarget(shortcut) is { } target) targets.Add(target);
    return targets;
  }

  static List<string> Find(string folder)
  {
    var found = new List<string>();
    var pending = new Stack<(string Path, int Depth)>();
    pending.Push((folder, 0));
    using var cursor = new DirectoryCursor();
    while (pending.Count > 0)
    {
      var (path, depth) = pending.Pop();
      if (!cursor.Open(path)) continue;
      while (cursor.MoveNext())
      {
        string name = cursor.Name;
        if (cursor.IsLink || !PathText.IsOrdinary(name)) continue;
        if (cursor.IsFolder && depth < DeepestFolder) pending.Push((Path.Combine(path, name), depth + 1));
        else if (name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) found.Add(Path.Combine(path, name));
      }
    }
    return found;
  }

  // Shell link format, MS-SHLLINK 2.1 and 2.3. Read directly so that a dead link is never searched for or repaired.
  public static string? ReadTarget(string shortcut)
  {
    try
    {
      if (new FileInfo(shortcut).Length > LargestShortcut) return null;
      byte[] data = File.ReadAllBytes(shortcut);
      if (data.Length < HeaderLength || BitConverter.ToInt32(data, 0) != HeaderLength) return null;

      int flags = BitConverter.ToInt32(data, FlagsOffset);
      if ((flags & HasLinkInfo) == 0) return null;
      int info = HeaderLength;
      if ((flags & HasTargetIdList) != 0) info += 2 + BitConverter.ToUInt16(data, info);

      if ((BitConverter.ToInt32(data, info + 8) & HasLocalPath) == 0) return null;
      bool isUnicode = BitConverter.ToInt32(data, info + 4) >= UnicodeHeaderLength;
      return isUnicode
        ? ReadUnicode(data, info + BitConverter.ToInt32(data, info + 28)) + ReadUnicode(data, info + BitConverter.ToInt32(data, info + 32))
        : ReadAnsi(data, info + BitConverter.ToInt32(data, info + 16)) + ReadAnsi(data, info + BitConverter.ToInt32(data, info + 24));
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException)
    {
      return null;
    }
  }

  static string ReadAnsi(byte[] data, int start) =>
    Encoding.Default.GetString(data, start, Array.IndexOf(data, (byte)0, start) - start);

  static string ReadUnicode(byte[] data, int start)
  {
    int end = start;
    while (data[end] != 0 || data[end + 1] != 0) end += 2;
    return Encoding.Unicode.GetString(data, start, end - start);
  }
}
