using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Secretary.Core;

// Reads the size of every file from the NTFS file table instead of opening each folder: seconds instead of minutes.
// Needs administrator rights. The drive is untrusted input, so every offset is checked against its record.
sealed unsafe class NtfsTable
{
  const int ChunkSize = 4 * 1024 * 1024, Alignment = 4096, SectorStride = 512;
  const int MostThreads = 8;
  const int RootRecord = 5, FirstUserRecord = 24;
  const long RecordNumberMask = 0xFFFFFFFFFFFF;

  const uint RecordSignature = 0x454C4946;
  const int InUse = 1, IsDirectory = 2;
  const uint StandardInformation = 0x10, AttributeList = 0x20, FileName = 0x30, Data = 0x80, ReparsePoint = 0xC0, EndOfAttributes = 0xFFFFFFFF;
  const int ResidentHeader = 24, MappedHeader = 64, MappedHeaderWithTotal = 72, FileNameHeader = 66;
  const byte DosName = 2;
  const uint NameSurrogateBit = 0x20000000;

  readonly struct Extent
  {
    public Extent(long first, long cluster, long count) => (First, Cluster, Count) = (first, cluster, count);
    public readonly long First, Cluster, Count;
  }

  readonly struct Chunk
  {
    public Chunk(long offset, int firstRecord, int recordCount) => (Offset, FirstRecord, RecordCount) = (offset, firstRecord, recordCount);
    public readonly long Offset;
    public readonly int FirstRecord, RecordCount;
  }

  // A file that needs a second look: it has several names, or its description is spread over several records.
  sealed class Entry
  {
    public readonly List<(int Parent, string Name)> Names = new();
    public bool IsFolder, IsLink;
    public long Size, Changed;
  }

  sealed record Candidate(int Parent, string Name, long Size, FileKind Kind, long Changed);

  readonly string volume;
  readonly Largest<Candidate> largest;
  readonly List<Extent> extents = new();
  readonly ConcurrentDictionary<int, Entry> spread = new();
  readonly ConcurrentBag<Entry> shared = new();
  int clusterSize, recordSize, recordCount;
  long tableLength;
  FolderNode?[] nodes = Array.Empty<FolderNode?>();
  int[] parents = Array.Empty<int>();

  NtfsTable(string volume, int largestCount) => (this.volume, largest) = (volume, new Largest<Candidate>(largestCount));

  // False when the drive cannot be read this way. The root is then unchanged.
  public static bool TryRead(string volume, FolderNode root, Largest<LargeFile> largest, CancellationToken cancel)
  {
    try { return new NtfsTable(volume, largest.Capacity).Read(root, largest, cancel); }
    // A damaged table can fail in any way. Whatever it was, the folders are walked instead.
    catch (Exception error) when (error is not OperationCanceledException)
    {
      root.Clear();
      return false;
    }
  }

  bool Read(FolderNode root, Largest<LargeFile> largestFiles, CancellationToken cancel)
  {
    using (var reader = new Reader(volume))
      if (!FindTable(reader)) return false;

    nodes = new FolderNode?[recordCount];
    parents = new int[recordCount];
    nodes[RootRecord] = root;

    var chunks = SplitIntoChunks();
    int next = -1;
    Exception? failure = null;
    var threads = Enumerable.Range(0, Math.Min(MostThreads, Environment.ProcessorCount)).Select(_ => new Thread(() =>
    {
      try
      {
        using var reader = new Reader(volume);
        for (int chunk = Interlocked.Increment(ref next); chunk < chunks.Count && !cancel.IsCancellationRequested; chunk = Interlocked.Increment(ref next))
          ReadChunk(reader, chunks[chunk]);
      }
      catch (Exception error) { Interlocked.CompareExchange(ref failure, error, null); }
    }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }).ToList();
    threads.ForEach(thread => thread.Start());
    threads.ForEach(thread => thread.Join());
    if (failure is not null) throw new IOException("The file table could not be read.", failure);
    if (cancel.IsCancellationRequested) return true;

    PlaceSpreadEntries();
    BuildTree(root, out var reached, out var isInComponentStore);
    PlaceSharedFiles(reached, isInComponentStore);
    for (int position = reached.Count - 1; position > 0; position--) reached[position].Parent!.Absorb(reached[position]);
    foreach (var file in largest.Snapshot().Reverse())
      if (IsReached(file.Parent, root))
        largestFiles.Offer(file.Size, new LargeFile(PathText.Join(nodes[file.Parent]!.Path, file.Name), file.Size, file.Kind, ToDate(file.Changed)));
    return true;
  }

  static DateTime ToDate(long fileTime)
  {
    try { return DateTime.FromFileTimeUtc(fileTime); }
    catch (ArgumentOutOfRangeException) { return default; }
  }

  // Layout

  bool FindTable(Reader reader)
  {
    reader.Read(0, Alignment);
    byte* boot = reader.Buffer;
    const ulong ntfs = 0x202020205346544E;
    if (*(ulong*)(boot + 3) != ntfs) return false;

    int sectorsPerCluster = boot[13] > 128 ? 1 << (256 - boot[13]) : boot[13];
    clusterSize = *(ushort*)(boot + 11) * sectorsPerCluster;
    sbyte recordSizeCode = (sbyte)boot[64];
    recordSize = recordSizeCode > 0 ? recordSizeCode * clusterSize : 1 << -recordSizeCode;
    long tableCluster = *(long*)(boot + 48);
    // Smaller clusters could split a record between two places on the disk. Such drives are read the slow way.
    if (recordSize is < 1024 or > Alignment || clusterSize < recordSize || clusterSize > ChunkSize || clusterSize % recordSize != 0) return false;

    byte[]? list = null;
    byte[] record = ReadRecordAt(reader, tableCluster * clusterSize);
    fixed (byte* start = record)
    {
      if (!IsUsable(start)) return false;
      for (byte* attribute = First(start); IsAttribute(start, attribute); attribute = Next(attribute))
      {
        uint type = *(uint*)attribute;
        if (type == Data && attribute[9] == 0 && IsMapped(attribute))
        {
          tableLength = *(long*)(attribute + 48);
          AddExtents(attribute, extents);
        }
        if (type == AttributeList) list = ReadContent(reader, attribute);
      }
    }
    if (list is not null && !AddListedExtents(reader, list)) return false;
    if (tableLength / recordSize is < FirstUserRecord or > int.MaxValue / 2) return false;
    recordCount = (int)(tableLength / recordSize);
    return true;
  }

  // A fragmented file table describes the rest of itself in records of its own.
  bool AddListedExtents(Reader reader, byte[] list)
  {
    var seen = new HashSet<long> { 0 };
    int length;
    for (int entry = 0; entry + 24 <= list.Length; entry += length)
    {
      length = BitConverter.ToUInt16(list, entry + 4);
      if (length < 24) return false;
      long number = BitConverter.ToInt64(list, entry + 16) & RecordNumberMask;
      if (BitConverter.ToUInt32(list, entry) != Data || !seen.Add(number)) continue;
      if (OffsetOf(number) is not { } offset) return false;
      fixed (byte* start = ReadRecordAt(reader, offset))
      {
        if (!IsUsable(start)) return false;
        for (byte* attribute = First(start); IsAttribute(start, attribute); attribute = Next(attribute))
          if (*(uint*)attribute == Data && attribute[9] == 0 && IsMapped(attribute)) AddExtents(attribute, extents);
      }
    }
    return true;
  }

  long? OffsetOf(long number)
  {
    long position = number * recordSize, cluster = position / clusterSize;
    foreach (var extent in extents)
      if (cluster >= extent.First && cluster < extent.First + extent.Count)
        return (extent.Cluster + cluster - extent.First) * clusterSize + position % clusterSize;
    return null;
  }

  List<Chunk> SplitIntoChunks()
  {
    var chunks = new List<Chunk>();
    foreach (var extent in extents)
    {
      long offset = extent.Cluster * clusterSize, record = extent.First * clusterSize / recordSize;
      long records = Math.Min(extent.Count * clusterSize / recordSize, recordCount - record);
      while (records > 0)
      {
        int count = (int)Math.Min(records, ChunkSize / recordSize);
        chunks.Add(new Chunk(offset, (int)record, count));
        offset += (long)count * recordSize;
        record += count;
        records -= count;
      }
    }
    return chunks;
  }

  byte[] ReadRecordAt(Reader reader, long offset)
  {
    long aligned = offset / Alignment * Alignment;
    reader.Read(aligned, Alignment);
    var record = new byte[recordSize];
    Marshal.Copy((IntPtr)(reader.Buffer + (offset - aligned)), record, 0, recordSize);
    return record;
  }

  byte[] ReadContent(Reader reader, byte* attribute)
  {
    if (!IsMapped(attribute))
    {
      if (!HasContent(attribute, 0, out byte* content, out uint contentLength)) return Array.Empty<byte>();
      var copy = new byte[contentLength];
      Marshal.Copy((IntPtr)content, copy, 0, copy.Length);
      return copy;
    }
    var parts = new List<Extent>();
    AddExtents(attribute, parts);
    long length = *(long*)(attribute + 48);
    if (length is < 0 or > ChunkSize) throw new IOException("The file table's own description is too long.");
    var data = new byte[length];
    foreach (var part in parts)
      for (long cluster = 0; cluster < part.Count; cluster++)
      {
        long start = (part.First + cluster) * clusterSize;
        if (start >= length) break;
        reader.Read((part.Cluster + cluster) * clusterSize, clusterSize);
        Marshal.Copy((IntPtr)reader.Buffer, data, (int)start, (int)Math.Min(clusterSize, length - start));
      }
    return data;
  }

  // Pairs of a length and a position relative to the previous one. A missing position is a hole.
  static void AddExtents(byte* attribute, List<Extent> found)
  {
    long first = *(long*)(attribute + 16), cluster = 0;
    byte* end = attribute + *(uint*)(attribute + 4);
    byte* run = attribute + *(ushort*)(attribute + 32);
    while (run < end && *run != 0)
    {
      int lengthBytes = *run & 15, positionBytes = *run >> 4;
      run++;
      if (lengthBytes is 0 or > 8 || positionBytes > 8 || run + lengthBytes + positionBytes > end) throw new IOException("Damaged cluster list.");
      long count = ReadNumber(run, lengthBytes, isSigned: false);
      run += lengthBytes;
      if (count <= 0) throw new IOException("Damaged cluster list.");
      if (positionBytes > 0)
      {
        cluster += ReadNumber(run, positionBytes, isSigned: true);
        if (cluster < 0) throw new IOException("Damaged cluster list.");
        found.Add(new Extent(first, cluster, count));
      }
      run += positionBytes;
      first += count;
    }
  }

  static long ReadNumber(byte* data, int length, bool isSigned)
  {
    long number = isSigned && (data[length - 1] & 0x80) != 0 ? -1 : 0;
    for (int position = length - 1; position >= 0; position--) number = number << 8 | data[position];
    return number;
  }

  // Records

  void ReadChunk(Reader reader, Chunk chunk)
  {
    int length = chunk.RecordCount * recordSize;
    reader.Read(chunk.Offset, (length + Alignment - 1) / Alignment * Alignment);
    for (int index = 0; index < chunk.RecordCount; index++)
    {
      byte* record = reader.Buffer + index * recordSize;
      if (IsUsable(record)) ReadRecord(record, chunk.FirstRecord + index);
    }
  }

  // Also undoes the check marks NTFS writes over the last two bytes of each sector.
  bool IsUsable(byte* record)
  {
    if (*(uint*)record != RecordSignature || (*(ushort*)(record + 22) & InUse) == 0) return false;
    int marks = *(ushort*)(record + 4), count = *(ushort*)(record + 6);
    if (count < 1 || marks + count * 2 > recordSize || (count - 1) * SectorStride > recordSize) return false;
    ushort mark = *(ushort*)(record + marks);
    for (int sector = 1; sector < count; sector++)
    {
      ushort* last = (ushort*)(record + sector * SectorStride - 2);
      if (*last != mark) return false;
      *last = *(ushort*)(record + marks + sector * 2);
    }
    return true;
  }

  static byte* First(byte* record) => record + *(ushort*)(record + 20);
  static byte* Next(byte* attribute) => attribute + *(uint*)(attribute + 4);
  static bool IsMapped(byte* attribute) => attribute[8] != 0;

  bool IsAttribute(byte* record, byte* attribute)
  {
    long left = record + recordSize - attribute;
    if (left < ResidentHeader || *(uint*)attribute == EndOfAttributes) return false;
    uint length = *(uint*)(attribute + 4);
    return length >= (IsMapped(attribute) ? MappedHeader : ResidentHeader) && length <= left;
  }

  static bool HasContent(byte* attribute, uint least, out byte* content, out uint length)
  {
    uint start = *(ushort*)(attribute + 20);
    length = *(uint*)(attribute + 16);
    content = attribute + start;
    return !IsMapped(attribute) && length >= least && (ulong)start + length <= *(uint*)(attribute + 4);
  }

  // Space on disk. Compressed and sparse files keep the real figure in a longer header.
  static long Allocated(byte* attribute)
  {
    if (!IsMapped(attribute) || *(long*)(attribute + 16) != 0) return 0;
    int headerEnd = attribute[9] > 0 ? *(ushort*)(attribute + 10) : *(ushort*)(attribute + 32);
    bool hasTotal = headerEnd >= MappedHeaderWithTotal && *(uint*)(attribute + 4) >= MappedHeaderWithTotal;
    return Math.Max(0, *(long*)(attribute + (hasTotal ? 64 : 40)));
  }

  static bool IsName(byte* attribute, out int parent, out char* name, out int length)
  {
    parent = length = 0;
    name = null;
    if (*(uint*)attribute != FileName || !HasContent(attribute, FileNameHeader, out byte* content, out uint contentLength)) return false;
    length = content[64];
    name = (char*)(content + FileNameHeader);
    long parentRecord = *(long*)content & RecordNumberMask;
    parent = parentRecord <= int.MaxValue ? (int)parentRecord : 0;
    return content[65] != DosName && length > 0 && FileNameHeader + length * 2 <= contentLength;
  }

  void ReadRecord(byte* record, int number)
  {
    long baseRecord = *(long*)(record + 32) & RecordNumberMask;
    bool isFolder = (*(ushort*)(record + 22) & IsDirectory) != 0, isSpread = baseRecord != 0, isLink = false;
    int nameCount = 0, parent = 0, nameLength = 0;
    char* name = null;
    long size = 0, changed = 0;

    for (byte* attribute = First(record); IsAttribute(record, attribute); attribute = Next(attribute))
      switch (*(uint*)attribute)
      {
        case StandardInformation when HasContent(attribute, 16, out byte* content, out _): changed = *(long*)(content + 8); break;
        case AttributeList: isSpread = true; break;
        case Data: size += Allocated(attribute); break;
        case ReparsePoint when HasContent(attribute, 4, out byte* content, out _): isLink = (*(uint*)content & NameSurrogateBit) != 0; break;
        case FileName when IsName(attribute, out int nameParent, out char* found, out int length):
          (nameCount, parent, nameLength) = (nameCount + 1, nameParent, length);
          name = found;
          break;
      }

    if (!isSpread && nameCount == 1)
    {
      if (isFolder) AddFolder(number, parent, new string(name, 0, nameLength), isLink);
      else AddFile(parent, name, nameLength, size, changed);
      return;
    }

    var entry = isSpread ? spread.GetOrAdd(baseRecord != 0 ? (int)Math.Min(baseRecord, int.MaxValue) : number, _ => new Entry()) : new Entry();
    lock (entry)
    {
      if (baseRecord == 0) (entry.IsFolder, entry.Changed) = (isFolder, changed);
      entry.IsLink |= isLink;
      entry.Size += size;
      for (byte* attribute = First(record); IsAttribute(record, attribute); attribute = Next(attribute))
        if (IsName(attribute, out int nameParent, out char* found, out int length)) entry.Names.Add((nameParent, new string(found, 0, length)));
    }
    if (!isSpread && nameCount > 1) shared.Add(entry);
  }

  void AddFolder(int number, int parent, string name, bool isLink)
  {
    if (isLink || number == RootRecord || number < 0 || number >= recordCount || parent <= 0 || parent >= recordCount) return;
    NodeOf(number).Name = name;
    parents[number] = parent;
  }

  FolderNode NodeOf(int number)
  {
    var node = Volatile.Read(ref nodes[number]);
    if (node is not null) return node;
    node = new FolderNode("", null);
    return Interlocked.CompareExchange(ref nodes[number], node, null) ?? node;
  }

  void AddFile(int parent, char* name, int nameLength, long size, long changed)
  {
    if (parent <= 0 || parent >= recordCount || parent == RootRecord && name[0] == '$' && IsMetadataName(new string(name, 0, nameLength))) return;
    var kind = FileKinds.Of(name, nameLength);
    NodeOf(parent).AddOwn(kind, size);
    if (size > largest.Threshold) largest.Offer(size, new Candidate(parent, new string(name, 0, nameLength), size, kind, changed));
  }

  static readonly HashSet<string> MetadataNames = new(StringComparer.Ordinal)
    { "$MFT", "$MFTMirr", "$LogFile", "$Volume", "$AttrDef", "$Bitmap", "$Boot", "$BadClus", "$Secure", "$UpCase", "$Extend" };

  static bool IsMetadataName(string name) => MetadataNames.Contains(name);

  // Tree

  void PlaceSpreadEntries()
  {
    foreach (var pair in spread)
    {
      var entry = pair.Value;
      if (entry.Names.Count == 0) continue;
      if (entry.IsFolder) AddFolder(pair.Key, entry.Names[0].Parent, entry.Names[0].Name, entry.IsLink);
      else shared.Add(entry);
    }
  }

  // Parents come before their children in the list.
  void BuildTree(FolderNode root, out List<FolderNode> reached, out HashSet<FolderNode> isInComponentStore)
  {
    var firstChild = new int[recordCount];
    var nextSibling = new int[recordCount];
    for (int number = recordCount - 1; number > 0; number--)
    {
      int parent = parents[number];
      if (parent == 0) continue;
      nextSibling[number] = firstChild[parent];
      firstChild[parent] = number;
    }

    reached = new List<FolderNode> { root };
    isInComponentStore = new HashSet<FolderNode>();
    var numbers = new List<int> { RootRecord };
    var children = new List<FolderNode>();
    for (int position = 0; position < reached.Count; position++)
    {
      var folder = reached[position];
      bool isStore = folder.IsComponentStore || isInComponentStore.Contains(folder);
      if (isStore) isInComponentStore.Add(folder);
      children.Clear();
      for (int number = firstChild[numbers[position]]; number != 0; number = nextSibling[number])
      {
        var child = nodes[number]!;
        if (position == 0 && IsMetadataName(child.Name)) continue;
        child.Parent = folder;
        if (isStore) isInComponentStore.Add(child);
        children.Add(child);
        reached.Add(child);
        numbers.Add(number);
      }
      folder.Folders = children.ToArray();
    }
  }

  bool IsReached(int number, FolderNode root) =>
    number > 0 && number < recordCount && nodes[number] is { } node && (node.Parent is not null || node == root);

  void PlaceSharedFiles(List<FolderNode> reached, HashSet<FolderNode> isInComponentStore)
  {
    var root = reached[0];
    foreach (var entry in shared)
    {
      (int Parent, string Name)? chosen = null;
      foreach (var name in entry.Names)
      {
        if (!IsReached(name.Parent, root)) continue;
        chosen ??= name;
        if (isInComponentStore.Contains(nodes[name.Parent]!)) continue;
        chosen = name;
        break;
      }
      if (chosen is { } place)
        fixed (char* start = place.Name) AddFile(place.Parent, start, place.Name.Length, entry.Size, entry.Changed);
    }
  }

  sealed class Reader : IDisposable
  {
    readonly SafeFileHandle volume;
    readonly IntPtr memory = Marshal.AllocHGlobal(ChunkSize + Alignment);

    public Reader(string path)
    {
      Buffer = (byte*)(((long)memory + Alignment - 1) / Alignment * Alignment);
      volume = Native.CreateFile(path, Native.GenericRead, Native.ShareAll, IntPtr.Zero, Native.OpenExisting, Native.FlagNoBuffering, IntPtr.Zero);
      if (volume.IsInvalid)
      {
        string reason = Native.LastError().Message;
        Dispose();
        throw new IOException(reason);
      }
    }

    public byte* Buffer { get; }

    public void Read(long offset, int count)
    {
      if (offset < 0 || count > ChunkSize) throw new IOException("Read outside the drive.");
      var position = new NativeOverlapped { OffsetLow = unchecked((int)offset), OffsetHigh = (int)(offset >> 32) };
      if (!Native.ReadFile(volume, Buffer, count, out int read, &position)) throw new IOException(Native.LastError().Message);
      if (read != count) throw new IOException("The drive ended early.");
    }

    public void Dispose()
    {
      volume.Dispose();
      Marshal.FreeHGlobal(memory);
    }
  }
}
