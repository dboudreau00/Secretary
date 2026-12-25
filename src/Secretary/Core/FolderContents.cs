namespace Secretary.Core;

sealed record FileItem(string Name, long Size, FileKind Kind, DateTime Changed);

static class FolderContents
{
  // The files directly in one folder, read now. An unreadable folder gives an empty list.
  public static List<FileItem> ReadFiles(string folder)
  {
    var files = new List<FileItem>();
    using var cursor = new DirectoryCursor();
    if (!cursor.Open(folder)) return files;
    while (cursor.MoveNext())
      if (!cursor.IsFolder && !cursor.IsLink)
      {
        string name = cursor.Name;
        files.Add(new FileItem(name, cursor.Allocated, FileKinds.Of(name), DateTime.FromFileTimeUtc(Math.Max(0, cursor.LastWrite))));
      }
    return files;
  }
}
