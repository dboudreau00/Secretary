using System.IO;
using System.IO.Compression;
using Secretary.Core;

namespace Secretary.Tests;

// The image was formatted and filled by Windows 11. ntfs-expected.txt lists what GetCompressedFileSize said about each file.
public sealed class NtfsImage : IDisposable
{
  public NtfsImage()
  {
    File.Create(Path).Dispose();
    Shell.Command($"fsutil sparse setflag \"{Path}\"");
    using var packed = new GZipStream(File.OpenRead(Fixture("ntfs.img.gz")), CompressionMode.Decompress);
    using var file = File.OpenWrite(Path);
    var block = new byte[64 * 1024];
    for (int filled; (filled = Fill(packed, block)) > 0; file.Position += block.Length)
      if (block.Any(value => value != 0))
      {
        file.Write(block, 0, filled);
        file.Position -= filled;
      }
    file.SetLength(file.Position);
  }

  public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"Secretary.{Guid.NewGuid():N}.img");

  public static readonly Dictionary<string, long> Expected = File.ReadAllLines(Fixture("ntfs-expected.txt")).Select(line => line.Split('\t'))
    .ToDictionary(fields => fields[0], fields => long.Parse(fields[1]));

  static string Fixture(string name) => System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fixtures", name);

  static int Fill(Stream stream, byte[] block)
  {
    Array.Clear(block, 0, block.Length);
    int total = 0;
    for (int read; total < block.Length && (read = stream.Read(block, total, block.Length - total)) > 0; total += read) { }
    return total;
  }

  public void Dispose() => File.Delete(Path);
}

public class NtfsTableTests : IClassFixture<NtfsImage>
{
  static readonly Dictionary<string, long> Expected = NtfsImage.Expected;
  readonly NtfsImage image;
  public NtfsTableTests(NtfsImage image) => this.image = image;

  const string ManyNames = @"Links\";

  (FolderNode Root, IReadOnlyList<LargeFile> Largest) Read()
  {
    var root = new FolderNode(@"Q:\", null);
    var largest = new Largest<LargeFile>(50);
    Assert.True(NtfsTable.TryRead(image.Path, root, largest, CancellationToken.None));
    return (root, largest.Snapshot());
  }

  static FolderNode Find(FolderNode root, string path) =>
    path.Split('\\').Aggregate(root, (node, name) => node.Folders.Single(folder => folder.Name == name));

  // Windows reports the plain length; on disk a file takes whole clusters. Tiny files live inside the file table instead.
  static long OnDisk(long size) => size < 1024 ? 0 : (size + 4095) / 4096 * 4096;

  static long ExpectedIn(string folder)
  {
    string prefix = folder + '\\';
    var files = Expected.Where(file => file.Key.StartsWith(prefix, StringComparison.Ordinal) && file.Key != @"Windows\WinSxS\amd64_part\shared.dll");
    return prefix == ManyNames ? OnDisk(files.First().Value) : files.Sum(file => OnDisk(file.Value));
  }

  [Fact]
  public void FolderSizesMatchWindows()
  {
    string[] folders = { "Videos", @"Videos\Trip", "Downloads", @"Windows\System32", @"Windows\WinSxS\amd64_part", "Links", "Images", "Streams", "Holes", "Fragments" };
    var root = Read().Root;
    Assert.Equal(folders.Select(folder => (folder, ExpectedIn(folder))), folders.Select(folder => (folder, Find(root, folder).Size)));
  }

  [Fact]
  public void EveryFileIsCountedOnce()
  {
    var root = Read().Root;
    int linkNames = Expected.Keys.Count(path => path.StartsWith(ManyNames, StringComparison.Ordinal));
    int system = root.Folders.Where(folder => folder.Name == "System Volume Information").Sum(folder => folder.FileCount);
    Assert.Equal(41, linkNames);
    Assert.Equal(Expected.Count - (linkNames - 1) - 1, root.FileCount - system);
    Assert.Equal(root.Size, root.SizesByKind().Sum());
  }

  // Counted separately, cluster by cluster: everything outside $Extend, where NTFS keeps its own logs.
  [Fact]
  public void TheTotalIsEveryClusterOfEveryFile() => Assert.Equal(15_732_736, Read().Root.Size);

  [Fact]
  public void LinksAndFileSystemFilesAreNotFolders()
  {
    var names = Read().Root.Folders.Select(folder => folder.Name).ToList();
    Assert.DoesNotContain("Loop", names);
    Assert.DoesNotContain("$Extend", names);
    Assert.Contains("Videos", names);
  }

  [Fact]
  public void LargestFilesHaveTheirFullPath()
  {
    var largest = Read().Largest;
    Assert.Equal(@"Q:\Fragments\broken.db", largest[0].Path);
    Assert.Equal(OnDisk(Expected[@"Fragments\broken.db"]), largest[0].Size);
    Assert.Contains(largest, file => file.Path == @"Q:\Windows\System32\shared.dll");
    Assert.Contains(largest, file => file.Path == "Q:\\Downloads\\R\u00e9sum\u00e9 \u5c65\u6b74.pdf");
    Assert.Equal(largest.OrderByDescending(file => file.Size).Select(file => file.Size), largest.Select(file => file.Size));
  }

  [Fact]
  public void OtherFilesAreRefused()
  {
    string other = image.Path + ".other";
    File.WriteAllBytes(other, new byte[1 << 20]);
    var root = new FolderNode(@"Q:\", null);
    Assert.False(NtfsTable.TryRead(other, root, new Largest<LargeFile>(5), CancellationToken.None));
    File.Delete(other);
    Assert.False(NtfsTable.TryRead(other, root, new Largest<LargeFile>(5), CancellationToken.None));
  }
}

// A damaged or hostile drive must never crash an elevated program. Either the read is refused or it finishes.
public class DamagedNtfsTests : IClassFixture<NtfsImage>
{
  const int TableLength = 1024 * 1024;
  readonly NtfsImage image;
  public DamagedNtfsTests(NtfsImage image) => this.image = image;

  [Fact]
  public void DamagedDrivesDoNotCrash()
  {
    var random = new Random(11);
    byte[] boot = Read(0, 512), table = Read(BitConverter.ToInt64(boot, 48) * 4096, TableLength);
    int refused = 0, finished = 0;
    for (int round = 0; round < 150; round++)
    {
      byte[] damagedBoot = (byte[])boot.Clone(), damagedTable = (byte[])table.Clone();
      if (round % 3 == 0)
        for (int change = 0; change < 4; change++) damagedBoot[11 + random.Next(70)] = (byte)random.Next(256);
      for (int change = 0; change < 1500; change++)
        if (change > 20 || round % 2 == 0) damagedTable[(change > 20 ? 24 * 1024 : 0) + random.Next(change > 20 ? TableLength - 24 * 1024 : 2048)] = (byte)random.Next(256);
      Write(0, damagedBoot);
      Write(BitConverter.ToInt64(boot, 48) * 4096, damagedTable);

      if (NtfsTable.TryRead(image.Path, new FolderNode(@"Q:\", null), new Largest<LargeFile>(20), CancellationToken.None)) finished++;
      else refused++;
    }
    Assert.True(refused > 10 && finished > 10, $"{refused} refused, {finished} finished");
  }

  byte[] Read(long offset, int count)
  {
    using var stream = File.OpenRead(image.Path);
    stream.Position = offset;
    var data = new byte[count];
    for (int read, total = 0; total < count && (read = stream.Read(data, total, count - total)) > 0; total += read) { }
    return data;
  }

  void Write(long offset, byte[] data)
  {
    using var stream = File.OpenWrite(image.Path);
    stream.Position = offset;
    stream.Write(data, 0, data.Length);
  }
}
