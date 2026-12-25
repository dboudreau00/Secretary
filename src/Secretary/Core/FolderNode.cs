namespace Secretary.Core;

// A folder in the size map. Totals include everything below it.
sealed class FolderNode
{
  static readonly FolderNode[] None = Array.Empty<FolderNode>();

  readonly long[] kinds = new long[FileKinds.Count];
  long size;
  int fileCount;

  public FolderNode(string name, FolderNode? parent) => (Name, Parent) = (name, parent);

  public string Name { get; internal set; }
  public FolderNode? Parent { get; internal set; }
  public FolderNode[] Folders { get; set; } = None;
  public bool IsUnreadable { get; set; }
  public long Size => Interlocked.Read(ref size);
  public int FileCount => Volatile.Read(ref fileCount);
  public string Path => Parent is null ? Name : PathText.Join(Parent.Path, Name);

  // Windows\WinSxS shares most of its files with the rest of Windows, so others get them first and it shows only what it adds.
  public bool IsComponentStore => Name.Equals("WinSxS", StringComparison.OrdinalIgnoreCase) && Parent is { Parent: { Parent: null } };

  public long SizeOf(FileKind kind) => Interlocked.Read(ref kinds[(int)kind]);

  public long[] SizesByKind()
  {
    var copy = new long[kinds.Length];
    for (int kind = 0; kind < copy.Length; kind++) copy[kind] = Interlocked.Read(ref kinds[kind]);
    return copy;
  }

  // Counts files here and in every folder above.
  public void Add(long[] addedKinds, int addedFiles)
  {
    long added = 0;
    foreach (long bytes in addedKinds) added += bytes;
    if (added == 0 && addedFiles == 0) return;
    for (var node = this; node is not null; node = node.Parent)
    {
      Interlocked.Add(ref node.size, added);
      Interlocked.Add(ref node.fileCount, addedFiles);
      for (int kind = 0; kind < addedKinds.Length; kind++)
        if (addedKinds[kind] != 0) Interlocked.Add(ref node.kinds[kind], addedKinds[kind]);
    }
  }

  // Counts one file here only. Absorb then carries finished folders upwards.
  public void AddOwn(FileKind kind, long bytes)
  {
    Interlocked.Add(ref size, bytes);
    Interlocked.Increment(ref fileCount);
    Interlocked.Add(ref kinds[(int)kind], bytes);
  }

  public void Absorb(FolderNode child)
  {
    size += child.size;
    fileCount += child.fileCount;
    for (int kind = 0; kind < kinds.Length; kind++) kinds[kind] += child.kinds[kind];
  }

  public void Clear()
  {
    Array.Clear(kinds, 0, kinds.Length);
    (size, fileCount, Folders) = (0, 0, None);
  }
}
