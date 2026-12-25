namespace Secretary.Core;

static class Volumes
{
  public static string RootOf(string path)
  {
    var root = new char[260];
    if (!Native.GetVolumePathName(path, root, (uint)root.Length)) throw Native.LastError();
    return new string(root, 0, Array.IndexOf(root, '\0'));
  }

  public static bool IsLocal(string path) => Native.GetDriveType(RootOf(path)) == Native.DriveFixed;

  public static bool AreSame(string first, string second) =>
    string.Equals(RootOf(first), RootOf(second), StringComparison.OrdinalIgnoreCase);
}
