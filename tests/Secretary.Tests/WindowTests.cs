using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Secretary.Core;
using Secretary.Interface;

namespace Secretary.Tests;

// WPF needs one thread for all windows. It must end with the tests, or the test process cannot exit.
public sealed class InterfaceThread : IDisposable
{
  readonly Thread thread;

  public InterfaceThread()
  {
    var ready = new TaskCompletionSource<Dispatcher>();
    thread = new Thread(() =>
    {
      var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
      app.InitializeComponent();
      app.DispatcherUnhandledException += (_, problem) =>
      {
        Failure.TrySetException(problem.Exception);
        problem.Handled = true;
      };
      Theme.Apply(isDark: true);
      ready.SetResult(Dispatcher.CurrentDispatcher);
      Dispatcher.Run();
    }) { IsBackground = true };
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    Dispatcher = ready.Task.Result;
  }

  public Dispatcher Dispatcher { get; }
  internal TaskCompletionSource<bool> Failure { get; set; } = new();

  public void Dispose()
  {
    Dispatcher.InvokeShutdown();
    thread.Join(TimeSpan.FromSeconds(10));
  }
}

// The real window, off screen, on a made-up profile and drive. Set SECRETARY_SCREENSHOTS to a folder to keep pictures.
public partial class WindowTests : IClassFixture<InterfaceThread>, IDisposable
{
  const long GB = 1L << 30, MB = 1L << 20;
  readonly InterfaceThread screen;

  readonly Sandbox sandbox = new();
  readonly StandInProvider provider = new();
  // What counts as installed on the made-up PC. The real list of this PC plays no part.
  IReadOnlyList<InstalledProgram> installed = Array.Empty<InstalledProgram>();
  public void Dispose() => sandbox.Dispose();

  // organizes: press Organize once the window has looked, so the test starts with the files moved.
  Task OnScreen(bool organizes, Func<MainWindow, Task> work, Action? before = null) => screen.Dispatcher.InvokeAsync(async () =>
  {
    before?.Invoke();
    screen.Failure = new TaskCompletionSource<bool>();
    var window = new MainWindow(() =>
    {
      var organizer = Organizer.ForFolders(sandbox.Places);
      organizer.Installed = () => installed;
      return organizer;
    }, _ => MadeUpDrive(), new AssistantClient(provider),
      // The drives are made up too, so no picture shows what is in the PC running the tests.
      () => new[] { Internal, Second, Stick })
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
      await Settle();
      if (organizes) await Organize(window);
      await work(window);
    }
  }).Task.Unwrap();

  static Task Settle() => Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

  static async Task Organize(MainWindow window)
  {
    var organize = Part<Button>(window, "organizeButton");
    if (organize.Visibility != Visibility.Visible) return;
    Click(organize);
    await Until(() => Part<OrganizedView>(window, "organizedView").IsEnabled);
  }

  [Fact]
  public Task AFolderIsOrganizedOnlyWhenAsked() => OnScreen(organizes: true, async window =>
  {
    Part<RadioButton>(window, "organizedTab").IsChecked = true;
    await Review(window, @"Documents\Taxes\2025");
    Assert.True(File.Exists(sandbox.PathOf(@"Documents\Taxes\2025\Return.pdf")));

    await Organize(window);

    Assert.Equal("Organized 2 documents", Part<TextBlock>(window, "outcome").Text);
    Assert.True(File.Exists(sandbox.PathOf(@"Documents\PDFs\Return.pdf")));
    Assert.True(File.Exists(sandbox.PathOf(@"Downloads\Printer\driver-setup.exe")));
    Assert.Equal(2, sandbox.History().Runs.Count);
  });

  static async Task Review(MainWindow window, string folder)
  {
    var organized = Part<OrganizedView>(window, "organizedView");
    organized.Select(OrganizedView.InFolders);
    await Settle();
    Click(Inside<Button>(Part<ListBox>(organized, "rows")).First(button => button.DataContext is FindItem find && find.Folder == folder));
    await Until(() => organized.IsEnabled);
  }

  static IEnumerable<T> Inside<T>(DependencyObject owner) where T : DependencyObject
  {
    for (int index = 0; index < VisualTreeHelper.GetChildrenCount(owner); index++)
    {
      var child = VisualTreeHelper.GetChild(owner, index);
      if (child is T wanted) yield return wanted;
      foreach (var deeper in Inside<T>(child)) yield return deeper;
    }
  }

  static T Part<T>(FrameworkElement owner, string name) => (T)owner.FindName(name);

  static async Task Picture(Window window, string name)
  {
    await Settle();
    if (Environment.GetEnvironmentVariable("SECRETARY_SCREENSHOTS") is not { Length: > 0 } folder) return;
    var content = (FrameworkElement)window.Content;
    var size = new Size(content.ActualWidth + content.Margin.Left + content.Margin.Right, content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
    var page = new DrawingVisual();
    using (var drawing = page.RenderOpen())
    {
      drawing.DrawRectangle(window.Background, null, new Rect(size));
      drawing.DrawRectangle(new VisualBrush(content) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(content.Margin.Left, content.Margin.Top, content.ActualWidth, content.ActualHeight) }, null,
        new Rect(content.Margin.Left, content.Margin.Top, content.ActualWidth, content.ActualHeight));
    }
    var picture = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
    picture.Render(page);
    var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
    using var file = File.Create(Path.Combine(folder, name + ".png"));
    encoder.Save(file);
  }

  void FillProfile()
  {
    foreach (string name in new[] { "Lease agreement 2026.pdf", "Boarding pass YHZ-YYZ.pdf", "Car insurance.pdf", "Invoice 20418.pdf" }) sandbox.Write(@"Downloads\" + name, new string(name[0], 90_000));
    sandbox.Write(@"Desktop\Cover letter.docx", new string('x', 40_000));
    sandbox.Write(@"Documents\Household budget.xlsx", new string('x', 70_000));
    sandbox.Write(@"Desktop\Ideas.txt", "ideas");
    sandbox.Write(@"Downloads\Firefox Setup 141.0.exe", new string('x', 300_000));
    sandbox.Write(@"Downloads\VLC-3.0.23-win64.msi", new string('x', 200_000));
    sandbox.Write(@"Downloads\putty.exe", "a program");
    sandbox.Write(@"Downloads\Annual report.pdf");
    sandbox.Write(@"Downloads\Annual report.pdf.crdownload");
    sandbox.Write(@"Documents\Taxes\2025\Return.pdf", new string('r', 50_000));
    sandbox.Write(@"Documents\Taxes\2025\Receipts.xlsx", new string('s', 50_000));
    sandbox.Write(@"Downloads\Printer\driver-setup.exe", new string('d', 50_000));
  }

  static DiskScan MadeUpDrive()
  {
    static FolderNode Folder(FolderNode parent, string name, params (FileKind Kind, long Size, int Files)[] content)
    {
      var folder = new FolderNode(name, parent);
      foreach (var (kind, size, files) in content)
      {
        var kinds = new long[FileKinds.Count];
        kinds[(int)kind] = size;
        folder.Add(kinds, files);
      }
      return folder;
    }
    var root = new FolderNode(@"C:\", null);
    var users = Folder(root, "Users");
    var sam = Folder(users, "sam");
    var videos = Folder(sam, "Videos", (FileKind.Media, 96 * GB, 212));
    sam.Folders = new[]
    {
      videos,
      Folder(sam, "AppData", (FileKind.Other, 21 * GB, 80211), (FileKind.Programs, 17 * GB, 9120), (FileKind.Archives, 6 * GB, 340), (FileKind.Pictures, 2 * GB, 9001)),
      Folder(sam, "Virtual Machines", (FileKind.DiskImages, 41 * GB, 14)),
      Folder(sam, "Downloads", (FileKind.Installers, 9 * GB, 41), (FileKind.Archives, 12 * GB, 63), (FileKind.Documents, 700 * MB, 380), (FileKind.DiskImages, 5 * GB, 1)),
      Folder(sam, "Pictures", (FileKind.Pictures, 19 * GB, 6120), (FileKind.Media, 3 * GB, 88)),
      Folder(sam, "Documents", (FileKind.Documents, 4 * GB, 2210), (FileKind.Archives, 1 * GB, 12)),
      Folder(sam, "Desktop", (FileKind.Documents, 120 * MB, 31)),
    };
    videos.Folders = new[] { Folder(videos, "Drone footage", (FileKind.Media, 11 * GB, 40)), Folder(videos, "Family", (FileKind.Media, 7 * GB, 61)) };
    users.Folders = new[] { sam, Folder(users, "Public", (FileKind.Media, 60 * MB, 4)) };
    root.Folders = new[]
    {
      users,
      Folder(root, "Windows", (FileKind.Programs, 19 * GB, 90211), (FileKind.Other, 9 * GB, 41002), (FileKind.Archives, 1 * GB, 90)),
      Folder(root, "Program Files", (FileKind.Programs, 22 * GB, 31002), (FileKind.Other, 9 * GB, 22011), (FileKind.Media, 1 * GB, 300)),
      Folder(root, "Program Files (x86)", (FileKind.Programs, 6 * GB, 9002), (FileKind.Other, 11 * GB, 12011)),
      Folder(root, "ProgramData", (FileKind.Other, 4 * GB, 8011), (FileKind.Installers, 3 * GB, 60)),
      Folder(root, "System Volume Information", (FileKind.Other, 6 * GB, 22)),
    };
    ((FolderNode)root.Folders[5]).IsUnreadable = false;
    return new DiskScan(root, 953 * GB, 953 * GB - root.Size - 3 * GB, new[]
    {
      new LargeFile(@"C:\Users\sam\Virtual Machines\Debian\Debian.vmdk", 31 * GB, FileKind.DiskImages, new DateTime(2026, 11, 2)),
      new LargeFile(@"C:\Users\sam\Videos\Wedding 4K master.mov", 24 * GB, FileKind.Media, new DateTime(2025, 6, 14)),
      new LargeFile(@"C:\hiberfil.sys", 12 * GB, FileKind.Other, new DateTime(2026, 12, 23)),
      new LargeFile(@"C:\Users\sam\Downloads\debian-13-amd64-DVD-1.iso", 5 * GB, FileKind.DiskImages, new DateTime(2026, 3, 9)),
      new LargeFile(@"C:\Users\sam\Downloads\photos-export.zip", 4 * GB, FileKind.Archives, new DateTime(2026, 8, 30)),
      new LargeFile(@"C:\Users\sam\Downloads\cuda_13.1_windows.exe", 3 * GB, FileKind.Installers, new DateTime(2026, 9, 1)),
    });
  }

  [Fact]
  public Task OrganizesWhenAskedAndUndoes() => OnScreen(organizes: true, async window =>
  {
    var outcome = Part<TextBlock>(window, "outcome");
    Assert.Equal("Organized 7 documents and 2 installers", outcome.Text);
    Assert.Equal("2 files left where they are", Part<Button>(window, "remark").Content);
    Assert.True(File.Exists(sandbox.PathOf(@"Downloads\Installers\Firefox Setup 141.0.exe")));

    var undo = Part<Button>(window, "undoButton");
    // The opening screen has its own Undo for each run. Everywhere else the header offers it.
    Assert.Equal(Visibility.Collapsed, undo.Visibility);
    Part<RadioButton>(window, "diskTab").IsChecked = true;
    Assert.Equal(Visibility.Visible, undo.Visibility);
    undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await Until(() => undo.Visibility == Visibility.Collapsed);

    Assert.Equal("Put back 9 files", outcome.Text);
    Assert.True(File.Exists(sandbox.PathOf(@"Downloads\Firefox Setup 141.0.exe")));
    Assert.False(Directory.Exists(sandbox.PathOf(@"Documents\PDFs")));
  });

  [Fact]
  public Task AReviewedFolderJoinsTheListAndNothingMoves() => OnScreen(organizes: false, async window =>
  {
    var before = sandbox.Snapshot();
    await Review(window, @"Documents\Taxes\2025");

    Assert.Equal("Organize 11 files", Part<Button>(window, "organizeButton").Content);
    Assert.Equal(11, Part<ListBox>(Part<OrganizedView>(window, "organizedView"), "rows").Items.Count);
    Assert.Equal(before, sandbox.Snapshot());
  });

  [Fact]
  public Task AnUntickedFileStaysWhereItIsAndStaysListed() => OnScreen(organizes: false, async window =>
  {
    var organized = Part<OrganizedView>(window, "organizedView");
    var rows = Part<ListBox>(organized, "rows");
    var organize = Part<Button>(window, "organizeButton");
    var all = Part<Button>(organized, "sectionAction");

    Assert.Equal("Untick all", all.Content);
    Click(all);
    Assert.Equal(("Organize", false, "Tick all"), (organize.Content, organize.IsEnabled, all.Content));
    Click(all);
    Assert.Equal(("Organize 9 files", true), (organize.Content, organize.IsEnabled));
    rows.Items.Cast<MoveItem>().Single(row => row.Name == "Ideas.txt").IsIncluded = false;
    Assert.Equal("Organize 8 files", organize.Content);
    await Picture(window, "unticked-dark");

    await Organize(window);

    Assert.True(File.Exists(sandbox.PathOf(@"Desktop\Ideas.txt")));
    Assert.True(File.Exists(sandbox.PathOf(@"Documents\Word documents\Cover letter.docx")));
    organized.Select(OrganizedView.Planned);
    await Settle();
    var left = Assert.Single(rows.Items.Cast<MoveItem>());
    Assert.Equal(("Ideas.txt", false), (left.Name, left.IsIncluded));
    Assert.False(organize.IsEnabled);
  });

  [Fact]
  public Task AFileThatChangedAfterItWasListedStays() => OnScreen(organizes: false, async window =>
  {
    sandbox.Write(@"Desktop\Ideas.txt", "more ideas than before");

    await Organize(window);

    Assert.True(File.Exists(sandbox.PathOf(@"Desktop\Ideas.txt")));
    Assert.True(File.Exists(sandbox.PathOf(@"Documents\Word documents\Cover letter.docx")));
    Assert.Equal("Organized 6 documents and 2 installers", Part<TextBlock>(window, "outcome").Text);
  });

  static async Task Until(Func<bool> isTrue)
  {
    for (int wait = 0; !isTrue(); wait++)
    {
      Assert.True(wait < 200, "The window did not get there in 10 seconds.");
      await Task.Delay(50);
    }
    await Settle();
  }

  [Fact]
  public Task OpeningMovesNothingUntilAsked()
  {
    string before = "";
    return OnScreen(organizes: false, async window =>
    {
      Assert.Equal(before, string.Join("|", sandbox.Snapshot()));
      Assert.Equal("Found 7 documents and 2 installers", Part<TextBlock>(window, "outcome").Text);
      Assert.False(Directory.Exists(sandbox.Places.HistoryFolder));
      await Picture(window, "found-dark");

      var organize = Part<Button>(window, "organizeButton");
      var label = Inside<TextBlock>(organize).Single();
      Assert.Equal("Organize 9 files", label.Text);
      Assert.NotEqual(((SolidColorBrush)organize.Background).Color, ((SolidColorBrush)label.Foreground).Color);
      await Organize(window);

      Assert.Equal(Visibility.Collapsed, organize.Visibility);
      Assert.Equal("Organized 7 documents and 2 installers", Part<TextBlock>(window, "outcome").Text);
    }, before: () => before = string.Join("|", sandbox.Snapshot()));
  }

  [Fact]
  public Task EveryViewShowsItsContent() => OnScreen(organizes: true, async window =>
  {
    Part<RadioButton>(window, "diskTab").IsChecked = true;
    var disk = Part<DiskView>(window, "diskView");
    var columns = Part<ItemsControl>(disk, "columnList").Items.Cast<ColumnItem>().Select(column => column.Folder.Name).ToList();
    Assert.Equal(new[] { @"C:\", "Users", "sam" }, columns);
    Assert.Equal("sam", Part<TextBlock>(disk, "detailName").Text);
    await Picture(window, "disk-dark");

    Part<RadioButton>(window, "largestTab").IsChecked = true;
    Assert.Equal(6, Part<ListBox>(Part<LargestView>(window, "largestView"), "files").Items.Count);
    await Picture(window, "largest-dark");

    Part<RadioButton>(window, "organizedTab").IsChecked = true;
    var organized = Part<OrganizedView>(window, "organizedView");
    var sections = Part<ListBox>(organized, "sections");
    Assert.Equal(new[] { 9, 2, 3 }, sections.Items.Cast<SectionItem>().Select(section => section.Count));
    await Picture(window, "organized-dark");
    organized.Select(OrganizedView.Stayed);
    await Picture(window, "stayed-dark");
    organized.Select(OrganizedView.InFolders);
    await Picture(window, "folders-dark");

    Theme.Apply(isDark: false);
    Part<RadioButton>(window, "diskTab").IsChecked = true;
    Part<RadioButton>(window, "foldersTab").IsChecked = true;
    await Picture(window, "disk-light");
    Part<RadioButton>(window, "largestTab").IsChecked = true;
    await Picture(window, "largest-light");
    Part<RadioButton>(window, "organizedTab").IsChecked = true;
    organized.SelectNewestRun();
    await Picture(window, "organized-light");
    Theme.Apply(isDark: true);
  });

  [Fact]
  public Task CopiesAreSetAsideOnlyWhenAsked() => OnScreen(organizes: true, async window =>
  {
    Part<RadioButton>(window, "duplicatesTab").IsChecked = true;
    var duplicates = Part<DuplicatesView>(window, "duplicatesView");
    var rows = Part<ListBox>(duplicates, "rows");
    await Until(() => rows.Items.Count > 0);

    Assert.Equal("3 files have copies", Part<TextBlock>(duplicates, "title").Text);
    Assert.Equal(new[] { "Stays", "Set aside", "Stays", "Set aside", "Set aside", "Stays", "Stays" }, rows.Items.Cast<CopyItem>().Select(row => row.State));
    Assert.Equal(new[] { "Set aside 1 copy", null, "Set aside 2 copies", null, null, null, null }, rows.Items.Cast<CopyItem>().Select(row => row.Action));
    Assert.Equal(Visibility.Collapsed, Part<ItemsControl>(window, "driveList").Visibility);
    await Picture(window, "duplicates-dark");
    Theme.Apply(isDark: false);
    await Picture(window, "duplicates-light");
    Theme.Apply(isDark: true);

    Inside<Button>(rows).First(button => button.DataContext is CopyItem { Action: "Set aside 2 copies" }).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await Until(() => Part<TextBlock>(window, "outcome").Text == "Set aside 2 copies");
    await Until(() => Part<TextBlock>(duplicates, "title").Text == "2 files have copies");

    Assert.True(File.Exists(sandbox.PathOf(@"Documents\Housing\Lease\Lease agreement 2026.pdf")));
    Assert.True(File.Exists(sandbox.PathOf(@"Downloads\Duplicates\Lease agreement 2026.pdf")));
    Assert.True(File.Exists(sandbox.PathOf(@"Downloads\Duplicates\Lease agreement 2026 (copy).pdf")));
    Assert.False(File.Exists(sandbox.PathOf(@"Documents\PDFs\Lease agreement 2026.pdf")));
    Assert.True(File.Exists(sandbox.PathOf(@"Videos\Wedding.mov")));

    var undo = Part<Button>(window, "undoButton");
    undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await Until(() => Part<TextBlock>(duplicates, "title").Text == "3 files have copies");
    Assert.True(File.Exists(sandbox.PathOf(@"Documents\PDFs\Lease agreement 2026.pdf")));
  }, before: () =>
  {
    sandbox.Write(@"Documents\Housing\Lease\Lease agreement 2026.pdf", new string('L', 90_000));
    sandbox.Write(@"Desktop\Lease agreement 2026 (copy).pdf", new string('L', 90_000));
    sandbox.Write(@"Videos\Wedding.mov", new string('w', 400_000));
    sandbox.Write(@"Pictures\Wedding.mov", new string('w', 400_000));
    sandbox.Write(@"Documents\Taxes\2025\Return (old).pdf", new string('r', 50_000));
  });

  [Fact]
  public Task FilesAreFiledByRulesAndByTheAssistant() => OnScreen(organizes: true, async window =>
  {
    Part<RadioButton>(window, "filingTab").IsChecked = true;
    var filing = Part<FilingView>(window, "filingView");
    var rows = Part<ListBox>(filing, "rows");
    var file = Part<Button>(filing, "fileButton");
    var ask = Part<Button>(filing, "askButton");
    var more = Part<Button>(filing, "moreButton");
    await Until(() => rows.Items.Count == 5);
    more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Assert.Equal(10, rows.Items.Count);

    Assert.Equal("5 files", Part<TextBlock>(filing, "title").Text);
    Assert.Equal("File 5", file.Content);
    Assert.Equal(new[] { "Travel", "Insurance", "Invoices", "Contracts", "", "Job applications", "", "", "", "" }, rows.Items.Cast<FilingItem>().Select(row => row.Folder));
    Assert.Equal(Visibility.Collapsed, ask.Visibility);
    Assert.Equal(Visibility.Collapsed, Part<StackPanel>(filing, "details").Visibility);
    await Picture(window, "filing-off-dark");
    Theme.Apply(isDark: false);
    await Picture(window, "filing-off-light");
    Theme.Apply(isDark: true);

    // Choosing a provider shows its model, and nothing can be asked without a key.
    var choices = Part<ItemsControl>(filing, "providers").Items.Cast<RadioButton>().ToList();
    Assert.Equal(new[] { "Off", "Claude", "OpenAI", "Gemini", "Grok", "Custom" }, choices.Select(choice => choice.Content));
    choices[1].IsChecked = true;
    Assert.Equal("claude-opus-5-6", Part<TextBox>(filing, "model").Text);
    Assert.Equal(("Ask Claude", false, "No key"), (ask.Content, ask.IsEnabled, Part<TextBlock>(filing, "keyState").Text));

    var key = Part<PasswordBox>(filing, "key");
    key.Password = "test-key-0123456789";
    Part<Button>(filing, "keyButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Assert.Equal(("", Visibility.Collapsed, "Forget"), (key.Password, key.Visibility, Part<Button>(filing, "keyButton").Content));
    Assert.Equal("Sends names only", Part<TextBlock>(filing, "keyState").Text);
    Assert.True(ask.IsEnabled);
    Assert.DoesNotContain("test-key", File.ReadAllText(Path.Combine(sandbox.Places.SettingsFolder, "Assistant.txt")));

    provider.Answer = """{"content":[{"type":"text","text":"[{\"id\":5,\"folder\":\"Invoices\",\"name\":\"2026-11 Hydro bill\"},{\"id\":7,\"folder\":\"Money\",\"name\":\"\"},{\"id\":9,\"folder\":\"Mozilla\"},{\"id\":8,\"folder\":\"..\\\\..\\\\Startup\"}]"}]}""";
    ask.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await Until(() => (string)file.Content == "File 8");

    var request = Assert.Single(provider.Requests);
    Assert.Equal("test-key-0123456789", request.Headers["x-api-key"]);
    Assert.Contains("scan0001.pdf", request.Body);
    Assert.DoesNotContain("the words inside", request.Body);
    var scan = rows.Items.Cast<FilingItem>().Single(row => row.Name == "scan0001.pdf");
    Assert.Equal(("Invoices", "2026-11 Hydro bill.pdf", "Claude"), (scan.Folder, scan.NewName, scan.From));
    Assert.False(rows.Items.Cast<FilingItem>().Single(row => row.Name == "Ideas.txt").CanInclude);
    Part<CheckBox>(filing, "sendsText").IsChecked = true;
    await Picture(window, "filing-dark");
    Theme.Apply(isDark: false);
    await Picture(window, "filing-light");
    Theme.Apply(isDark: true);

    rows.Items.Cast<FilingItem>().Single(row => row.Name == "Cover letter.docx").IsIncluded = false;
    Assert.Equal("File 7", file.Content);
    file.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await Until(() => Part<TextBlock>(window, "outcome").Text == "Filed 7 files");
    await Until(() => rows.Items.Count == 3);

    Assert.True(File.Exists(sandbox.PathOf(@"Documents\PDFs\Invoices\2026-11 Hydro bill.pdf")));
    Assert.True(File.Exists(sandbox.PathOf(@"Documents\PDFs\Invoices\Invoice 20418.pdf")));
    Assert.True(File.Exists(sandbox.PathOf(@"Documents\Spreadsheets\Money\Household budget.xlsx")));
    Assert.True(File.Exists(sandbox.PathOf(@"Downloads\Installers\Mozilla\Firefox Setup 141.0.exe")));
    Assert.True(File.Exists(sandbox.PathOf(@"Documents\Word documents\Cover letter.docx")));
    Assert.True(File.Exists(sandbox.PathOf(@"Documents\Text files\Ideas.txt")));
    Assert.False(Directory.Exists(sandbox.PathOf(@"Documents\Startup")));

    Part<Button>(window, "undoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await Until(() => Part<TextBlock>(window, "outcome").Text == "Put back 7 files");
    Assert.True(File.Exists(sandbox.PathOf(@"Documents\PDFs\scan0001.pdf")));
    Assert.False(Directory.Exists(sandbox.PathOf(@"Documents\PDFs\Invoices")));
  }, before: () => sandbox.Write(@"Downloads\scan0001.pdf", "the words inside"));

  [Fact]
  public Task AnAssistantProblemIsSaidAndNothingChanges() => OnScreen(organizes: true, async window =>
  {
    Part<RadioButton>(window, "filingTab").IsChecked = true;
    var filing = Part<FilingView>(window, "filingView");
    var ask = Part<Button>(filing, "askButton");
    await Until(() => Part<ListBox>(filing, "rows").Items.Count == 5);
    Assert.Equal(("Ask Grok", true), (ask.Content, ask.IsEnabled));

    provider.Status = System.Net.HttpStatusCode.Unauthorized;
    ask.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await Until(() => Part<TextBlock>(filing, "status").Text == "Grok refused the key");
    Assert.Equal(("Ask Grok", "File 5"), (ask.Content, Part<Button>(filing, "fileButton").Content));
  }, before: () =>
  {
    var store = new AssistantStore(sandbox.Places.SettingsFolder);
    store.Save(new AssistantSettings { Provider = Provider.Grok });
    store.SaveKey(Provider.Grok, "test-key-0123456789");
  });

  [Fact]
  public Task AnInstallerOfAnInstalledProgramIsFiledButNeverAskedAbout() => OnScreen(organizes: true, async window =>
  {
    Part<RadioButton>(window, "filingTab").IsChecked = true;
    var filing = Part<FilingView>(window, "filingView");
    var rows = Part<ListBox>(filing, "rows");
    var file = Part<Button>(filing, "fileButton");
    await Until(() => rows.Items.Count == 6);
    var installer = rows.Items.Cast<FilingItem>().Single(row => row.Name == "notepad-setup.exe");
    Assert.Equal(("Already installed", "Installed", true), (installer.Folder, installer.From, installer.IsIncluded));
    Assert.Equal("File 6", file.Content);

    // The stand-in answers for every row it is sent, by the number it was sent under.
    provider.Answer = """{"choices":[{"message":{"content":"[{\"id\":6,\"folder\":\"Money\"},{\"id\":8,\"folder\":\"Mozilla\"}]"}}]}""";
    Part<Button>(filing, "askButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await Until(() => (string)file.Content == "File 8");
    string asked = Assert.Single(provider.Requests).Body;
    Assert.DoesNotContain("notepad-setup", asked);
    Assert.Contains("Firefox Setup 141.0.exe", asked);
    Assert.Equal(("Already installed", "Installed"), (installer.Folder, installer.From));
    Assert.Equal("Money", rows.Items.Cast<FilingItem>().Single(row => row.Name == "Household budget.xlsx").Folder);

    file.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await Until(() => Part<TextBlock>(window, "outcome").Text == "Filed 8 files");
    Assert.True(File.Exists(sandbox.PathOf(@"Downloads\Installers\Already installed\notepad-setup.exe")));
    Assert.True(File.Exists(sandbox.PathOf(@"Downloads\Installers\Mozilla\Firefox Setup 141.0.exe")));
  }, before: () =>
  {
    string program = sandbox.WriteBytes(@"Downloads\notepad-setup.exe", File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "notepad.exe")));
    installed = new[] { new InstalledProgram(InstallerDetails.Read(program)!.Product!, "Microsoft Corporation", "99.0.0.0") };
    var store = new AssistantStore(sandbox.Places.SettingsFolder);
    store.Save(new AssistantSettings { Provider = Provider.Grok });
    store.SaveKey(Provider.Grok, "test-key-0123456789");
  });

  [Fact]
  public Task ACustomServerOnThisPcIsAskedAtItsAddress() => OnScreen(organizes: true, async window =>
  {
    Part<RadioButton>(window, "filingTab").IsChecked = true;
    var filing = Part<FilingView>(window, "filingView");
    var ask = Part<Button>(filing, "askButton");
    var rows = Part<ListBox>(filing, "rows");
    await Until(() => rows.Items.Count == 5);
    Part<Button>(filing, "setupButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    Part<ItemsControl>(filing, "providers").Items.Cast<RadioButton>().Last().IsChecked = true;
    Assert.Equal(Visibility.Visible, Part<StackPanel>(filing, "addressPart").Visibility);
    Assert.Equal("http://localhost:11434/v1", Part<TextBox>(filing, "address").Text);
    Assert.Equal(("Ask Custom", false), (ask.Content, ask.IsEnabled));

    var model = Part<TextBox>(filing, "model");
    model.Focus();
    model.Text = "llama-local";
    Part<TextBox>(filing, "address").Focus();
    await Until(() => ask.IsEnabled);
    await Picture(window, "filing-custom-dark");

    provider.Answer = """{"choices":[{"message":{"content":"[{\"id\":6,\"folder\":\"Money\"}]"}}]}""";
    ask.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await Until(() => (string)Part<Button>(filing, "fileButton").Content == "File 6");
    var request = Assert.Single(provider.Requests);
    Assert.Equal("http://localhost:11434/v1/chat/completions", request.Address.ToString());
    Assert.False(request.Headers.ContainsKey("Authorization"));
    Assert.Contains("llama-local", request.Body);
  });

  [Fact]
  public Task SpaceTicksARowAndANarrowWindowStillFits() => OnScreen(organizes: true, async window =>
  {
    Part<RadioButton>(window, "filingTab").IsChecked = true;
    var filing = Part<FilingView>(window, "filingView");
    var rows = Part<ListBox>(filing, "rows");
    var file = Part<Button>(filing, "fileButton");
    await Until(() => rows.Items.Count == 6);
    Assert.Equal("File 6", file.Content);
    Part<Button>(filing, "moreButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Part<Button>(filing, "setupButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await Settle();

    void PressOn(UIElement target, System.Windows.Input.Key key) =>
      target.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, key)
      { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
    void Press(System.Windows.Input.Key key) => PressOn((ListBoxItem)rows.ItemContainerGenerator.ContainerFromItem(rows.SelectedItem), key);

    // An arrow key chooses the next provider, and goes round at the ends.
    var choices = Part<ItemsControl>(filing, "providers").Items.Cast<RadioButton>().ToList();
    PressOn(choices[0], System.Windows.Input.Key.Right);
    Assert.True(choices[1].IsChecked);
    Assert.Equal("claude-opus-5-6", Part<TextBox>(filing, "model").Text);
    PressOn(choices[1], System.Windows.Input.Key.Left);
    PressOn(choices[0], System.Windows.Input.Key.Left);
    Assert.True(choices[5].IsChecked);
    PressOn(choices[5], System.Windows.Input.Key.Right);
    Assert.True(choices[0].IsChecked);
    Assert.Equal(Visibility.Collapsed, Part<StackPanel>(filing, "details").Visibility);
    rows.SelectedIndex = 0;
    await Settle();
    Press(System.Windows.Input.Key.Space);
    Assert.Equal("File 5", file.Content);
    Press(System.Windows.Input.Key.Space);
    Assert.Equal("File 6", file.Content);
    rows.SelectedItem = rows.Items.Cast<FilingItem>().First(row => !row.CanInclude);
    await Settle();
    Press(System.Windows.Input.Key.Space);
    Assert.Equal("File 6", file.Content);

    (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
    Part<ItemsControl>(filing, "providers").Items.Cast<RadioButton>().ElementAt(1).IsChecked = true;
    await Settle();
    var ticks = Part<CheckBox>(filing, "suggestsNames");
    var edge = ticks.TranslatePoint(new Point(ticks.ActualWidth, 0), filing);
    Assert.True(edge.X <= filing.ActualWidth - 20, $"The ticks end at {edge.X:N0} of {filing.ActualWidth:N0}.");
    Assert.True(Part<TextBox>(filing, "model").ActualWidth >= 180);
    await Picture(window, "filing-narrow-dark");

    Part<RadioButton>(window, "duplicatesTab").IsChecked = true;
    var duplicates = Part<DuplicatesView>(window, "duplicatesView");
    await Until(() => Part<ListBox>(duplicates, "rows").Items.Count > 0);
    var setAside = Inside<Button>(Part<ListBox>(duplicates, "rows")).First(button => button.IsVisible);
    foreach (var button in new[] { setAside, Part<Button>(duplicates, "allButton") })
      Assert.True(button.TranslatePoint(new Point(button.ActualWidth, 0), duplicates).X <= duplicates.ActualWidth, "A button is cut off.");
    await Picture(window, "duplicates-narrow-dark");
  }, before: () =>
  {
    sandbox.Write(@"Documents\Housing\Lease\Lease agreement 2026.pdf", new string('L', 90_000));
    sandbox.Write(@"Desktop\Lease agreement 2026 (copy).pdf", new string('L', 90_000));
  });

  // Read only, on the profile of whoever runs the tests. It counts and times, and names no file.
  [Fact]
  public void TheRealProfileIsSearchedInReasonableTime()
  {
    if (Environment.GetEnvironmentVariable("SECRETARY_REAL_PROFILE") is not { Length: > 0 } report) return;
    using var organizer = Organizer.ForDesktopUser()!;
    using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(8));
    var clock = System.Diagnostics.Stopwatch.StartNew();
    int seen = 0;
    var sets = organizer.FindCopies(progress => seen = progress.Files, limit.Token);
    var copies = clock.Elapsed;
    clock.Restart();
    var rows = organizer.SuggestFiling(limit.Token);
    File.WriteAllText(report, $"files considered {seen}\ncopy search {copies.TotalSeconds:N1} s, stopped early {limit.IsCancellationRequested}\n"
      + $"sets {sets.Count}, with a movable copy {sets.Count(set => set.Movable > 0)}, extra bytes {sets.Sum(set => set.Extra)}\n"
      + $"filing rows {rows.Count}, suggested {rows.Count(row => row.HasAny)}, read in {clock.Elapsed.TotalSeconds:N1} s\n");
  }

  public WindowTests(InterfaceThread screen)
  {
    this.screen = screen;
    FillProfile();
  }
}
