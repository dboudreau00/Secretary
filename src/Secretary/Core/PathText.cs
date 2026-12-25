using System.IO;

namespace Secretary.Core;

// Linux tools can leave names on a drive that System.IO.Path refuses with an exception.
static class PathText
{
  static readonly char[] Forbidden = Path.GetInvalidFileNameChars();

  public static bool IsOrdinary(string name) => name.Length > 0 && name.IndexOfAny(Forbidden) < 0;

  public static string Join(string folder, string name) => folder.EndsWith("\\", StringComparison.Ordinal) ? folder + name : folder + '\\' + name;
}
