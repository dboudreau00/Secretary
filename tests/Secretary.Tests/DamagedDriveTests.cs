using System.IO;
using System.Text;
using Secretary.Core;

namespace Secretary.Tests;

public class DamagedDriveTests : IDisposable
{
  readonly Sandbox sandbox = new();
  public void Dispose() => sandbox.Dispose();

  [Theory]
  // A table said to be a thousand billion bytes long, and one whose own list starts before the drive does.
  [InlineData(0x80u, 0L, 1_024_000_000_000L)]
  [InlineData(0x20u, -1L, 4096L)]
  public void ADamagedTableIsLeftToTheFolderWalk(uint type, long firstCluster, long length)
  {
    var image = new byte[16 * 1024];
    void Put(int at, byte[] value) => value.CopyTo(image, at);
    Put(3, Encoding.ASCII.GetBytes("NTFS    "));
    Put(11, BitConverter.GetBytes((ushort)512));
    image[13] = 8;
    image[64] = 0xF6;
    Put(48, BitConverter.GetBytes(1L));

    const int record = 4096, attribute = record + 56;
    Put(record, Encoding.ASCII.GetBytes("FILE"));
    Put(record + 4, BitConverter.GetBytes((ushort)48));
    Put(record + 6, BitConverter.GetBytes((ushort)1));
    Put(record + 20, BitConverter.GetBytes((ushort)56));
    Put(record + 22, BitConverter.GetBytes((ushort)1));
    Put(attribute, BitConverter.GetBytes(type));
    Put(attribute + 4, BitConverter.GetBytes(72u));
    image[attribute + 8] = 1;
    Put(attribute + 16, BitConverter.GetBytes(firstCluster));
    Put(attribute + 32, BitConverter.GetBytes((ushort)64));
    Put(attribute + 48, BitConverter.GetBytes(length));
    Put(attribute + 64, new byte[] { 0x11, 1, 1, 0 });
    Put(attribute + 72, BitConverter.GetBytes(uint.MaxValue));

    string path = sandbox.PathOf("damaged.img");
    File.WriteAllBytes(path, image);
    var root = new FolderNode(@"Q:\", null);

    Assert.False(NtfsTable.TryRead(path, root, new Largest<LargeFile>(10), CancellationToken.None));
    Assert.Empty(root.Folders);
  }

  [Theory]
  [InlineData(2, 100)]
  [InlineData(100, 2)]
  public void AWalkStopsAtItsDeepestFolderAndItsMostFolders(int deepest, int most)
  {
    sandbox.WriteBytes(@"Deep\One\Two\Three\file.bin", new byte[100_000]);
    var root = new FolderNode(sandbox.PathOf("Deep"), null);

    new FolderWalk(root, new Largest<LargeFile>(10), true, deepest, most).Run(CancellationToken.None);

    var two = root.Folders.Single().Folders.Single();
    Assert.Empty(two.Folders);
    Assert.True(two.IsUnreadable);
    Assert.Equal(0, root.FileCount);
  }
}
