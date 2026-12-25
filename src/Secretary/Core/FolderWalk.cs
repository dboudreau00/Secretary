using System.Runtime.InteropServices;

namespace Secretary.Core;

// Measures a drive by opening every folder. Works on any file system, but security software checks each folder,
// so more threads gain nothing.
sealed class FolderWalk
{
  const int ThreadCount = 4;
  // A file with several names (hard links) is counted once. Smaller files are not worth the memory.
  const long SharedFileCheckFrom = 16 * 1024;
  // Folder lists can be stale for a file that is being written, so large files are asked directly.
  const long ExactSizeFrom = 64 * 1024 * 1024;
  // A damaged FAT or exFAT drive can hold folders that contain themselves. These end such a walk;
  // no sound drive comes near them.
  const int DeepestFolder = 256, MostFolders = 2_000_000;

  readonly struct Pending
  {
    public Pending(string path, FolderNode node, int depth) => (Path, Node, Depth) = (path, node, depth);
    public readonly string Path;
    public readonly FolderNode Node;
    public readonly int Depth;
  }

  readonly FolderNode root;
  readonly Largest<LargeFile> largest;
  readonly bool canShareFiles;
  readonly Stack<Pending> waiting = new();
  readonly List<Pending> postponed = new();
  readonly SeenFiles seenFiles = new();
  readonly int deepest, most;
  int working, folders;
  bool isDone;

  public FolderWalk(FolderNode root, Largest<LargeFile> largest, bool canShareFiles, int deepest = DeepestFolder, int most = MostFolders)
  {
    (this.deepest, this.most) = (deepest, most);
    this.root = root;
    this.largest = largest;
    this.canShareFiles = canShareFiles;
  }

  public void Run(CancellationToken cancel)
  {
    waiting.Push(new Pending(root.Name, root, 0));
    var threads = Enumerable.Range(0, ThreadCount)
      .Select(_ => new Thread(() => Work(cancel)) { IsBackground = true, Priority = ThreadPriority.BelowNormal }).ToList();
    threads.ForEach(thread => thread.Start());
    threads.ForEach(thread => thread.Join());
  }

  void Work(CancellationToken cancel)
  {
    using var cursor = new DirectoryCursor();
    var kinds = new long[FileKinds.Count];
    var found = new List<Pending>();
    while (Take(out var item))
    {
      found.Clear();
      if (!cancel.IsCancellationRequested) Read(item, cursor, kinds, found);
      Finish(found);
    }
  }

  bool Take(out Pending item)
  {
    lock (waiting)
    {
      while (waiting.Count == 0)
      {
        if (working == 0 && postponed.Count > 0)
        {
          postponed.ForEach(waiting.Push);
          postponed.Clear();
          break;
        }
        if (isDone |= working == 0)
        {
          Monitor.PulseAll(waiting);
          item = default;
          return false;
        }
        Monitor.Wait(waiting);
      }
      item = waiting.Pop();
      working++;
      return true;
    }
  }

  void Finish(List<Pending> found)
  {
    lock (waiting)
    {
      foreach (var item in found)
        if (item.Node.IsComponentStore) postponed.Add(item);
        else waiting.Push(item);
      working--;
      if (found.Count > 0 || working == 0) Monitor.PulseAll(waiting);
    }
  }

  unsafe void Read(Pending item, DirectoryCursor cursor, long[] kinds, List<Pending> found)
  {
    if (!cursor.Open(item.Path))
    {
      item.Node.IsUnreadable = true;
      return;
    }

    Array.Clear(kinds, 0, kinds.Length);
    int files = 0;
    while (cursor.MoveNext())
    {
      if (cursor.IsLink) continue;
      if (cursor.IsFolder)
      {
        string name = cursor.Name;
        if (item.Depth >= deepest || Interlocked.Increment(ref folders) > most) item.Node.IsUnreadable = true;
        else found.Add(new Pending(PathText.Join(item.Path, name), new FolderNode(name, item.Node), item.Depth + 1));
        continue;
      }

      long size = cursor.Allocated;
      if (size >= ExactSizeFrom) size = ExactSize(PathText.Join(item.Path, cursor.Name)) ?? size;
      if (canShareFiles && size >= SharedFileCheckFrom && !seenFiles.Add(cursor.FileId)) continue;

      var kind = FileKinds.Of(cursor.NamePointer, cursor.NameLength);
      kinds[(int)kind] += size;
      files++;
      if (size > largest.Threshold)
        largest.Offer(size, new LargeFile(PathText.Join(item.Path, cursor.Name), size, kind, DateTime.FromFileTimeUtc(cursor.LastWrite)));
    }
    item.Node.Folders = found.Select(child => child.Node).ToArray();
    item.Node.Add(kinds, files);
  }

  static long? ExactSize(string path)
  {
    using var file = Native.CreateFile(Native.Extended(path), Native.FileReadAttributes, Native.ShareAll, IntPtr.Zero,
      Native.OpenExisting, Native.FlagOpenReparsePoint | Native.FlagBackupSemantics, IntPtr.Zero);
    return !file.IsInvalid && Native.GetFileInformationByHandleEx(file, Native.FileStandardInfoClass, out Native.FileStandardInfo info,
      (uint)Marshal.SizeOf<Native.FileStandardInfo>()) ? info.AllocationSize : null;
  }

  sealed class SeenFiles
  {
    const int ShardCount = 16;
    readonly HashSet<long>[] shards = Enumerable.Range(0, ShardCount).Select(_ => new HashSet<long>()).ToArray();

    public bool Add(long fileId)
    {
      var shard = shards[(int)((ulong)fileId % ShardCount)];
      lock (shard) return shard.Add(fileId);
    }
  }
}
