using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Secretary.Core;
using Secretary.Interface;

namespace Secretary.Tests;

// Drives that come and go. All of them are made up; the drives of this PC play no part.
public partial class WindowTests
{
  static readonly string SystemRoot = Path.GetPathRoot(Environment.SystemDirectory);
  static readonly LocalDrive Internal = new(SystemRoot, "", 953 * GB, 270 * GB, false, 1);
  static readonly LocalDrive Second = new(@"Q:\", "Games", 1863 * GB, 1180 * GB, false, 2);
  static readonly LocalDrive Stick = new(@"R:\", "SANDISK", 57 * GB, 12 * GB, true, 3);
  static readonly LocalDrive Unnamed = new(@"S:\", "", 29 * GB, 28 * GB, true, 4);
  static readonly LocalDrive External = new(@"T:\", "Photo archive 2009 to 2026", 3725 * GB, 402 * GB, true, 5);

  // Written on the interface thread, read by the listing.
  volatile LocalDrive[] plugged = { Internal };
  readonly List<string> opened = new();

  Task OnDrives(Func<string, DiskScan> open, Func<MainWindow, Task> work) => screen.Dispatcher.InvokeAsync(async () =>
  {
    screen.Failure = new TaskCompletionSource<bool>();
    var window = new MainWindow(() => Organizer.ForFolders(sandbox.Places), isPreview: true, root =>
    {
      lock (opened) opened.Add(root);
      return open(root);
    }, new AssistantClient(provider), () => plugged)
    { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
    window.Show();
    try
    {
      await await Task.WhenAny(RunAsync(), screen.Failure.Task);
    }
    finally { window.Close(); }

    async Task RunAsync()
    {
      await window.StartAsync();
      Part<RadioButton>(window, "diskTab").IsChecked = true;
      await Settle();
      await work(window);
    }
  }).Task.Unwrap();

  static DiskScan Small(string root, string file = "Holiday.mov")
  {
    var node = new FolderNode(root, null);
    var photos = new FolderNode("Photos", node);
    var kinds = new long[FileKinds.Count];
    kinds[(int)FileKind.Media] = 40 * GB;
    photos.Add(kinds, 300);
    node.Folders = new[] { photos };
    return new DiskScan(node, 57 * GB, 12 * GB, new[] { new LargeFile(root + file, 4 * GB, FileKind.Media, new DateTime(2026, 7, 1)) });
  }

  static List<RadioButton> Choices(MainWindow window) => Part<ItemsControl>(window, "driveList").Items.Cast<RadioButton>().ToList();
  static string[] Roots(MainWindow window) => Choices(window).Select(choice => (string)choice.Tag).ToArray();
  static RadioButton Choice(MainWindow window, LocalDrive drive) => Choices(window).Single(choice => (string)choice.Tag == drive.Root);
  static string Usage(MainWindow window) => Part<TextBlock>(Part<DiskView>(window, "diskView"), "usage").Text;
  static string[] Largest(MainWindow window) => Part<ListBox>(Part<LargestView>(window, "largestView"), "files").Items.Cast<LargeFileItem>().Select(file => file.Path).ToArray();

  [DllImport("user32.dll")]
  static extern IntPtr SendMessage(IntPtr window, int message, IntPtr first, IntPtr second);

  // The message Windows sends every window, with a DEV_BROADCAST_VOLUME.
  static void Announce(Window window, LocalDrive drive, bool isGone, int kind = 2)
  {
    const int size = 20;
    var about = Marshal.AllocHGlobal(size);
    try
    {
      Marshal.Copy(new[] { size, kind, 0, 1 << drive.Root[0] - 'A', 0 }, 0, about, 5);
      SendMessage(new WindowInteropHelper(window).Handle, DriveChange.Message, (IntPtr)(isGone ? 0x8004 : 0x8000), about);
    }
    finally { Marshal.FreeHGlobal(about); }
  }

  [Fact]
  public Task EveryDriveIsShownAndOneClickOpensIt()
  {
    plugged = new[] { Internal, Second, Stick, Unnamed, External };
    return OnDrives(root => root == SystemRoot ? MadeUpDrive() : Small(root), async window =>
    {
      await Until(() => Choices(window).Count == 5);
      Assert.Equal(new[]
      {
        $"{Internal.Letter} Internal drive, 270 GB free of 953 GB",
        "Q: Games, internal drive, 1.15 TB free of 1.82 TB",
        "R: SANDISK, removable drive, 12.0 GB free of 57.0 GB",
        "S: Removable drive, 28.0 GB free of 29.0 GB",
        "T: Photo archive 2009 to 2026, removable drive, 402 GB free of 3.64 TB",
      }, Choices(window).Select(AutomationProperties.GetName));
      Assert.True(Choice(window, Internal).IsChecked);
      await Picture(window, "drives-dark");

      Choice(window, Stick).IsChecked = true;
      await Until(() => Usage(window).StartsWith("R:"));
      Assert.Equal(new[] { @"R:\Holiday.mov" }, Largest(window));
      Theme.Apply(isDark: false);
      await Picture(window, "drives-stick-light");
      Part<RadioButton>(window, "largestTab").IsChecked = true;
      await Picture(window, "drives-largest-light");
      Theme.Apply(isDark: true);
      Part<RadioButton>(window, "diskTab").IsChecked = true;

      // Going back is instant: what was read is kept.
      Choice(window, Internal).IsChecked = true;
      await Until(() => Usage(window).StartsWith(@"C:"));
      Choice(window, Stick).IsChecked = true;
      await Until(() => Usage(window).StartsWith("R:"));
      Assert.Single(opened, @"R:\");

      (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
      await Settle();
      var list = Part<ItemsControl>(window, "driveList");
      var content = (FrameworkElement)window.Content;
      foreach (var choice in Choices(window))
      {
        var start = choice.TranslatePoint(new Point(0, 0), content);
        Assert.True(start.X >= 0 && start.X + choice.ActualWidth <= content.ActualWidth + 1, $"{choice.Tag} runs out of the window.");
      }
      await Picture(window, "drives-narrow-dark");
    });
  }

  [Fact]
  public Task PluggingInAndPullingOutUpdatesTheList() => OnDrives(root => root == SystemRoot ? MadeUpDrive() : Small(root), async window =>
  {
    await Until(() => Choices(window).Count == 1);
    var first = Choices(window)[0];
    plugged = new[] { Internal, Stick };
    Announce(window, Stick, isGone: false);
    await Until(() => Choices(window).Count == 2);
    Assert.Same(first, Choices(window)[0]);

    Choice(window, Stick).IsChecked = true;
    await Until(() => Usage(window).StartsWith("R:"));

    plugged = new[] { Internal };
    Announce(window, Stick, isGone: true);
    await Until(() => Usage(window).StartsWith("C:"));
    Assert.Equal(new[] { SystemRoot }, Roots(window));
    Assert.True(Choice(window, Internal).IsChecked);
    Assert.DoesNotContain(@"R:\Holiday.mov", Largest(window));

    // Back again: read anew, not from memory.
    plugged = new[] { Internal, Stick };
    Announce(window, Stick, isGone: false);
    await Until(() => Choices(window).Count == 2);
    Assert.StartsWith("C:", Usage(window));
    Choice(window, Stick).IsChecked = true;
    await Until(() => Usage(window).StartsWith("R:"));
    Assert.Equal(2, opened.Count(root => root == @"R:\"));
  });

  [Fact]
  public async Task PullingOutADriveWhileItIsReadStopsAndForgetsIt()
  {
    plugged = new[] { Internal, Stick };
    using var gate = new ManualResetEventSlim();
    using var reached = new ManualResetEventSlim();
    try
    {
      await OnDrives(root =>
      {
        if (root == SystemRoot) return MadeUpDrive();
        reached.Set();
        gate.Wait(TimeSpan.FromSeconds(30));
        throw new IOException("The device is not ready.");
      }, async window =>
      {
        var disk = Part<DiskView>(window, "diskView");
        await Until(() => Choices(window).Count == 2);
        Choice(window, Stick).IsChecked = true;
        await Until(() => reached.IsSet);
        Assert.Equal("Reading R:", Part<TextBlock>(disk, "progressText").Text);
        Assert.Equal("Reading R:", Part<TextBlock>(Part<LargestView>(window, "largestView"), "progressText").Text);

        // The same stick is back at once, so the list alone would not show that it was gone.
        Announce(window, Stick, isGone: true);
        Announce(window, Stick, isGone: false);
        await Until(() => Usage(window).StartsWith("C:"));
        gate.Set();
        await Task.Delay(100);
        await Settle();
        Assert.StartsWith("C:", Usage(window));
        Assert.Equal(Visibility.Collapsed, Part<StackPanel>(disk, "progress").Visibility);
        await Until(() => Choices(window).Count == 2);
      });
    }
    finally { gate.Set(); }
  }

  [Fact]
  public Task AnotherStickBehindTheSameLetterIsReadAnew()
  {
    plugged = new[] { Internal, Stick };
    return OnDrives(root => root == SystemRoot ? MadeUpDrive() : Small(root, plugged[1].Label + ".mov"), async window =>
    {
      await Until(() => Choices(window).Count == 2);
      Choice(window, Stick).IsChecked = true;
      await Until(() => Largest(window).SequenceEqual(new[] { @"R:\SANDISK.mov" }));

      plugged = new[] { Internal, Stick with { Label = "KINGSTON", Serial = 9 } };
      Announce(window, Stick, isGone: false);
      await Until(() => Largest(window).SequenceEqual(new[] { @"R:\KINGSTON.mov" }));
      Assert.StartsWith("R: KINGSTON", AutomationProperties.GetName(Choice(window, Stick)));
    });
  }

  [Fact]
  public Task ADriveThatCannotBeReadSaysSoOnBothTabs()
  {
    plugged = new[] { Internal, Stick };
    return OnDrives(root => root == SystemRoot ? MadeUpDrive() : throw new IOException("The device is not ready."), async window =>
    {
      await Until(() => Choices(window).Count == 2);
      Choice(window, Stick).IsChecked = true;
      var largest = Part<LargestView>(window, "largestView");
      await Until(() => Part<TextBlock>(largest, "progressText").Text == "R: could not be read");
      Assert.Equal("The device is not ready.", Part<TextBlock>(Part<DiskView>(window, "diskView"), "progressCount").Text);
      Choice(window, Internal).IsChecked = true;
      await Until(() => Usage(window).StartsWith("C:"));
      Assert.Equal("", Part<TextBlock>(largest, "progressText").Text);
    });
  }

  [Fact]
  public void OnlyMessagesAboutDrivesCount()
  {
    Assert.False(DriveChange.TryRead((IntPtr)7, IntPtr.Zero, out _));
    Assert.False(DriveChange.TryRead((IntPtr)0x8004, IntPtr.Zero, out _));
    var about = Marshal.AllocHGlobal(20);
    try
    {
      Marshal.Copy(new[] { 20, 2, 0, 1 << 4 | 1 << 6, 0 }, 0, about, 5);
      Assert.True(DriveChange.TryRead((IntPtr)0x8004, about, out var gone));
      Assert.Equal(new[] { @"E:\", @"G:\" }, gone);
      Assert.True(DriveChange.TryRead((IntPtr)0x8000, about, out gone));
      Assert.Empty(gone);
      Marshal.WriteInt32(about, 4, 5); // An interface of a device, not a volume.
      Assert.False(DriveChange.TryRead((IntPtr)0x8004, about, out _));
    }
    finally { Marshal.FreeHGlobal(about); }
  }

  // Reads the list of this PC but names nothing.
  [Fact]
  public void TheSystemDriveIsListedAsInternal()
  {
    var system = LocalDrive.List().Single(drive => string.Equals(drive.Root, SystemRoot, StringComparison.OrdinalIgnoreCase));
    Assert.True(system.Capacity > system.Free && system.Free > 0 && system.Serial != 0);
    Assert.False(system.IsRemovable);
  }

  // A folder stands in for the drive. A reader that is left open would keep it from being deleted, as it would keep a stick from being ejected.
  [Theory, InlineData(false), InlineData(true)]
  public void NothingStaysOpenAfterAScan(bool isCancelled)
  {
    string folder = Path.Combine(sandbox.Root, "stick");
    for (int index = 0; index < 40; index++) Directory.CreateDirectory(Path.Combine(folder, $"{index}", "inner"));
    File.WriteAllText(Path.Combine(folder, "1", "a.txt"), "content");
    using var cancel = new CancellationTokenSource();
    if (isCancelled) cancel.Cancel();
    var root = new FolderNode(folder, null);
    new FolderWalk(root, new Largest<LargeFile>(10), canShareFiles: false).Run(cancel.Token);
    ColumnItem.Load(root, new DiskScan(root, 100, 0, Array.Empty<LargeFile>()), isRaised: false);

    Assert.Equal(isCancelled ? 0 : 1, root.FileCount);
    // Opening without sharing fails if anyone else still has the folder open.
    foreach (string path in Directory.GetDirectories(folder, "*", SearchOption.AllDirectories).Prepend(folder))
      using (var handle = Native.CreateFile(path, Native.GenericRead, 0, IntPtr.Zero, Native.OpenExisting, Native.FlagBackupSemantics, IntPtr.Zero))
        Assert.False(handle.IsInvalid, path);
  }
}
