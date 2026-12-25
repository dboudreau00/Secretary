using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using Secretary.Core;

namespace Secretary.Tests;

public class FolderWalkTests : IDisposable
{
  readonly Sandbox sandbox = new();
  public void Dispose() => sandbox.Dispose();

  FolderNode Root(bool canShareFiles = true) => Walk(canShareFiles).Root;

  (FolderNode Root, IReadOnlyList<LargeFile> Largest) Walk(bool canShareFiles = true)
  {
    var root = new FolderNode(sandbox.Places.Profile, null);
    var largest = new Largest<LargeFile>(300);
    new FolderWalk(root, largest, canShareFiles).Run(CancellationToken.None);
    return (root, largest.Snapshot());
  }

  static FolderNode Child(FolderNode node, string name) => node.Folders.Single(folder => folder.Name == name);

  [Fact]
  public void TotalsAddUpThroughEveryLevel()
  {
    sandbox.WriteBytes(@"Videos\film.mkv", new byte[1_000_000]);
    sandbox.WriteBytes(@"Videos\Trip\clip.mp4", new byte[500_000]);
    sandbox.WriteBytes(@"Downloads\big.zip", new byte[300_000]);
    sandbox.WriteBytes(@"Downloads\setup.exe", new byte[200_000]);

    var root = Root();

    var videos = Child(root, "Videos");
    Assert.InRange(videos.Size, 1_500_000, 1_510_000);
    Assert.Equal(videos.Size, videos.SizeOf(FileKind.Media));
    Assert.Equal(2, videos.FileCount);
    Assert.Equal(1, Child(videos, "Trip").FileCount);
    Assert.InRange(root.SizeOf(FileKind.Archives), 300_000, 305_000);
    Assert.InRange(root.SizeOf(FileKind.Installers), 200_000, 205_000);
    Assert.Equal(root.Size, root.SizesByKind().Sum());
    Assert.Equal(root.Size, root.Folders.Sum(folder => folder.Size));
    Assert.Equal(4, root.FileCount);
    Assert.Equal(sandbox.PathOf(@"Videos\Trip"), Child(videos, "Trip").Path);
  }

  [Fact]
  public void JunctionsAreNotFollowed()
  {
    sandbox.WriteBytes(@"Videos\film.mkv", new byte[100_000]);
    Shell.Command($"mklink /J \"{sandbox.PathOf("Loop")}\" \"{sandbox.Places.Profile}\"");
    try
    {
      var root = Root();
      Assert.Equal(1, root.FileCount);
      Assert.DoesNotContain(root.Folders, folder => folder.Name == "Loop");
    }
    finally { Directory.Delete(sandbox.PathOf("Loop")); }
  }

  [Fact]
  public void AFileWithTwoNamesCountsOnce()
  {
    string first = sandbox.WriteBytes(@"Videos\film.mkv", new byte[400_000]);
    Shell.Command($"mklink /H \"{sandbox.PathOf(@"Music\same.mkv")}\" \"{first}\"");
    Assert.InRange(Root().Size, 400_000, 410_000);
    Assert.InRange(Root(canShareFiles: false).Size, 800_000, 820_000);
  }

  [Fact]
  public void SparseFilesCountTheSpaceTheyUse()
  {
    string path = sandbox.Write(@"Videos\disk.vhdx", "x");
    Shell.Command($"fsutil sparse setflag \"{path}\"");
    using (var stream = new FileStream(path, FileMode.Open)) stream.SetLength(3L << 30);
    var root = Root();
    Assert.InRange(root.SizeOf(FileKind.DiskImages), 0, 1 << 20);
  }

  [Fact]
  public void FoldersBeyondTheOldPathLimitAreRead()
  {
    string path = sandbox.Places.Downloads;
    while (path.Length < 400)
    {
      path = Path.Combine(path, new string('d', 50));
      Assert.True(Native.CreateDirectory(Native.Extended(path), IntPtr.Zero));
    }
    File.Move(sandbox.WriteBytes("deep.zip", new byte[70_000]), Path.Combine(sandbox.Places.Downloads, "deep.zip"));
    Assert.True(Native.MoveFileEx(Native.Extended(sandbox.PathOf(@"Downloads\deep.zip")), Native.Extended(Path.Combine(path, "deep.zip")), 0));

    var (root, largest) = Walk();

    Assert.InRange(root.SizeOf(FileKind.Archives), 70_000, 75_000);
    Assert.Equal(Path.Combine(path, "deep.zip"), largest[0].Path);
    Shell.Command($"rd /s /q \"{Native.Extended(Path.Combine(sandbox.Places.Downloads, new string('d', 50)))}\"");
  }

  [Fact]
  public void AFolderWithoutPermissionIsMarkedAndTheRestIsRead()
  {
    sandbox.WriteBytes(@"Videos\film.mkv", new byte[100_000]);
    string closed = Directory.CreateDirectory(sandbox.PathOf("Closed")).FullName;
    var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
    var security = Directory.GetAccessControl(closed);
    security.AddAccessRule(rule);
    Directory.SetAccessControl(closed, security);
    try
    {
      var root = Root();
      Assert.True(Child(root, "Closed").IsUnreadable);
      Assert.Equal(1, root.FileCount);
    }
    finally
    {
      security.RemoveAccessRule(rule);
      Directory.SetAccessControl(closed, security);
    }
  }

  [Fact]
  public void AFolderListLongerThanOneReadIsComplete()
  {
    const int files = 1000;
    string longName = new('n', 120);
    for (int file = 0; file < files; file++) File.WriteAllBytes(sandbox.PathOf($@"Music\{longName}{file}"), new byte[1]);
    Assert.True(files * (104 + 2 * longName.Length) > 256 * 1024);

    var (root, largest) = Walk();

    Assert.Equal(files, root.FileCount);
    Assert.DoesNotContain(root.Folders, folder => folder.IsUnreadable);
  }

  [Fact]
  public void OnlyTheLargestAreKept()
  {
    var largest = new Largest<string>(3);
    foreach (int size in new[] { 5, 9, 1, 7, 7, 3 })
      if (size > largest.Threshold) largest.Offer(size, $"size {size}");
    Assert.Equal(new[] { "size 9", "size 7", "size 7" }, largest.Snapshot());
  }
}
