using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Secretary.Core;

namespace Secretary.Interface;

partial class MainWindow : Window
{
  readonly Func<Organizer?> findOrganizer;
  readonly bool isPreview;
  readonly Func<string, DiskScan> openDrive;
  readonly Func<IReadOnlyList<LocalDrive>> listDrives;
  readonly AssistantClient assistant;
  readonly CancellationTokenSource closing = new();
  readonly Dictionary<string, DiskScan> finishedScans = new(StringComparer.OrdinalIgnoreCase);
  CancellationTokenSource scanning = new(), searching = new();
  Organizer? organizer;
  Plan plan = new();
  Run? latestRun;
  bool isMoving, isCloseWanted;
  // In preview, the loose files have not been organized yet.
  bool isPreviewPending;
  // The Organized list stays off the screen until there is something to list.
  bool isListed;
  // What the Duplicates and Filing tabs show is read when a tab is opened, and again after files moved.
  bool areCopiesStale = true, isFilingStale = true;
  int filingSearch;

  public MainWindow(Func<Organizer?> findOrganizer, bool isPreview, Func<string, DiskScan>? openDrive = null, AssistantClient? assistant = null,
    Func<IReadOnlyList<LocalDrive>>? listDrives = null)
  {
    (this.findOrganizer, this.isPreview, this.openDrive) = (findOrganizer, isPreview, openDrive ?? (root => new DiskScan(root)));
    this.assistant = assistant ?? new AssistantClient();
    this.listDrives = listDrives ?? LocalDrive.List;
    InitializeComponent();
    organizedTab.IsChecked = true;
    var screen = SystemParameters.WorkArea;
    (MinWidth, MinHeight) = (Math.Min(MinWidth, screen.Width), Math.Min(MinHeight, screen.Height));
    (Width, Height) = (Math.Min(Width, screen.Width), Math.Min(Height, screen.Height));
    SourceInitialized += (_, _) => Theme.PaintTitleBar(this);
    SourceInitialized += (_, _) => WatchDrives();
  }

  // Called once, right after the window opens.
  public async Task StartAsync()
  {
    string systemDrive = Path.GetPathRoot(Environment.SystemDirectory);
    ShowDrives(systemDrive);
    diskView.ShowProgress("", "");
    await OrganizeLooseFilesAsync();
    await Task.WhenAll(ScanAsync(systemDrive), SearchAsync());
  }

  // Organizing

  async Task OrganizeLooseFilesAsync()
  {
    Say("Organizing your files");
    await MoveAsync(async () =>
    {
      organizer = await Task.Run(findOrganizer);
      if (organizer is null)
      {
        Say("Nothing was moved", "The signed-in user could not be identified.");
        return;
      }
      filingView.Use(organizer, assistant);
      plan = await Task.Run(organizer.PlanLooseFiles);
      if (isPreview) ShowPreview();
      else await ExecuteAsync(plan);
    });
    await ShowOpenTabAsync();
  }

  void ShowPreview()
  {
    int installers = plan.Moves.Count(move => move.IsInstaller);
    Say(plan.Moves.Count == 0 ? "Nothing loose to organize" : $"{Wording.DocumentsAndInstallers(plan.Moves.Count - installers, installers)} would be organized",
      "Preview. Nothing has moved.");
    isPreviewPending = plan.Moves.Count > 0;
    organizeButton.Visibility = isPreviewPending ? Visibility.Visible : Visibility.Collapsed;
    ShowList(plan);
  }

  async Task ExecuteAsync(Plan wanted, Func<int, string>? outcome = null)
  {
    latestRun = await Task.Run(() => organizer!.Execute(wanted, closing.Token));
    var records = latestRun?.Records ?? Array.Empty<MoveRecord>();
    int done = latestRun?.DoneCount ?? 0;
    Say(outcome is null || done == 0 ? Wording.Outcome(records) : outcome(done));
    areCopiesStale = isFilingStale = true;
    int stayed = plan.Skipped.Count + records.Count(record => record.State == MoveState.Failed);
    if (stayed > 0) Remark($"{Wording.Files(stayed)} left where {(stayed == 1 ? "it is" : "they are")}");
    ShowUndo();
    // Something else was moved while a preview is waiting: the preview is worked out again and stays.
    if (isPreviewPending && wanted != plan)
    {
      var again = await Task.Run(organizer!.PlanLooseFiles);
      again.Skipped.AddRange(wanted.Skipped);
      plan = again;
      isPreviewPending = plan.Moves.Count > 0;
    }
    else isPreviewPending = false;
    organizeButton.Visibility = isPreviewPending ? Visibility.Visible : Visibility.Collapsed;
    ShowList(isPreviewPending ? plan : null);
    organizedView.SelectNewestRun();
  }

  void ShowList(Plan? preview)
  {
    organizedView.Show(organizer!, plan.Skipped, preview);
    isListed = true;
    ShowViews();
  }

  // Only one change to the user's files at a time, and the window stays open until it is done.
  async Task MoveAsync(Func<Task> work)
  {
    if (isMoving) return;
    isMoving = true;
    undoButton.IsEnabled = organizeButton.IsEnabled = organizedView.IsEnabled = duplicatesView.IsEnabled = filingView.IsEnabled = false;
    try { await work(); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
    {
      Say("Organizing stopped", error.Message);
    }
    finally
    {
      isMoving = false;
      undoButton.IsEnabled = organizeButton.IsEnabled = organizedView.IsEnabled = duplicatesView.IsEnabled = filingView.IsEnabled = true;
      if (isCloseWanted) Close();
    }
  }

  async Task SearchAsync()
  {
    if (organizer is null) return;
    organizedView.ShowFinds(await Task.Run(() => organizer.Search(closing.Token)));
  }

  async void OnOrganizeNow(object sender, RoutedEventArgs click) => await MoveAsync(() => ExecuteAsync(plan));

  async void OnUndoLatest(object sender, RoutedEventArgs click) => await UndoAsync(latestRun!, latestRun!.Records);

  async void OnUndoRequested(Run run, IReadOnlyList<MoveRecord> records) => await UndoAsync(run, records);

  Task UndoAsync(Run run, IReadOnlyList<MoveRecord> records) => MoveAsync(async () =>
  {
    int wanted = records.Count(record => record.State == MoveState.Done);
    var stuck = await Task.Run(() => organizer!.Undo(run, records));
    Say(stuck.Count == 0 ? $"Put back {Wording.Files(wanted)}" : $"Put back {wanted - stuck.Count:N0} of {Wording.Files(wanted)}",
      stuck.Count == 0 ? null : $"{Path.GetFileName(stuck[0].Move.Target)}: {stuck[0].Problem}");
    ShowUndo();
    organizedView.Refresh();
    areCopiesStale = isFilingStale = true;
    await ShowOpenTabAsync();
  });

  async void OnFolderRequested(FolderFind find) => await MoveAsync(async () =>
  {
    var folderPlan = await Task.Run(() => organizer!.PlanFolder(find.Path));
    plan.Skipped.AddRange(folderPlan.Skipped);
    organizedView.RemoveFind(find);
    await ExecuteAsync(folderPlan);
    if (latestRun is null)
    {
      Say("Nothing was moved", $"Every file in {Path.GetFileName(find.Path)} was left where it is.");
      organizedView.Select(OrganizedView.Stayed);
    }
  });

  // Duplicates and filing

  // All the sets move in one run, so one Undo puts everything back.
  async void OnSetAsideRequested(IReadOnlyList<CopySet> sets) => await MoveAsync(async () =>
  {
    bool wasCurrent = !areCopiesStale;
    var copiesPlan = await Task.Run(() => organizer!.PlanCopies(sets));
    plan.Skipped.AddRange(copiesPlan.Skipped);
    await ExecuteAsync(copiesPlan, done => $"Set aside {Wording.Copies(done)}");
    if (latestRun is null) Say("Nothing was set aside", WhyNot(copiesPlan));

    // The list is still right once the copies that moved are taken off it. A new search would read the drive again.
    var moved = (latestRun?.Records ?? Array.Empty<MoveRecord>()).Where(record => record.State == MoveState.Done).Select(record => record.Move.Source);
    duplicatesView.Forget(new HashSet<string>(moved, StringComparer.OrdinalIgnoreCase));
    areCopiesStale = !wasCurrent;
    await ShowOpenTabAsync();
  });

  async void OnFileRequested(IReadOnlyList<Suggestion> chosen) => await MoveAsync(async () =>
  {
    var filingPlan = await Task.Run(() => organizer!.PlanFiling(chosen));
    plan.Skipped.AddRange(filingPlan.Skipped);
    await ExecuteAsync(filingPlan, done => $"Filed {Wording.Files(done)}");
    if (latestRun is null) Say("Nothing was filed", WhyNot(filingPlan));
    await ShowOpenTabAsync();
  });

  static string? WhyNot(Plan wanted) =>
    wanted.Skipped.FirstOrDefault() is { } first ? $"{Path.GetFileName(first.Path)}: {SkipReasons.Text(first.Reason)}" : null;

  Task ShowOpenTabAsync() =>
    duplicatesTab.IsChecked == true ? ShowCopiesAsync() : filingTab.IsChecked == true ? ShowFilingAsync() : Task.CompletedTask;

  // One search at a time: a new one stops the one before it.
  async Task ShowCopiesAsync()
  {
    if (organizer is null || !areCopiesStale) return;
    areCopiesStale = false;
    searching.Cancel();
    var search = searching = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
    var cancel = search.Token;
    duplicatesView.ShowProgress(new CopyProgress(0, 0, 0, 0, 0));
    void Tell(CopyProgress progress) => Dispatcher.BeginInvoke(new Action(() =>
    {
      if (search == searching && !cancel.IsCancellationRequested) duplicatesView.ShowProgress(progress);
    }));
    var sets = await Task.Run(() => organizer.FindCopies(Tell, cancel));
    if (cancel.IsCancellationRequested) return;
    // Nothing reported from here on may put the progress back over the result.
    search.Cancel();
    duplicatesView.Show(sets, organizer.Places);
  }

  async Task ShowFilingAsync()
  {
    if (organizer is null || !isFilingStale || filingView.IsAsking) return;
    isFilingStale = false;
    int search = ++filingSearch;
    filingView.ShowProgress("Reading your files");
    var suggestions = await Task.Run(() => organizer.SuggestFiling(closing.Token));
    if (search == filingSearch && !closing.IsCancellationRequested) filingView.Show(suggestions, organizer.Places);
  }

  // The Organized tab has its own button for each run.
  void ShowUndo() => undoButton.Visibility =
    latestRun is { DoneCount: > 0 } && organizedTab.IsChecked != true ? Visibility.Visible : Visibility.Collapsed;

  void Say(string title, string? detail = null)
  {
    outcome.Text = title;
    remark.Visibility = Visibility.Collapsed;
    notice.Text = detail ?? "";
    notice.Visibility = detail is null ? Visibility.Collapsed : Visibility.Visible;
  }

  void Remark(string text)
  {
    remark.Content = text;
    remark.Visibility = Visibility.Visible;
  }

  void OnRemark(object sender, RoutedEventArgs click)
  {
    organizedTab.IsChecked = true;
    if (plan.Skipped.Count > 0) organizedView.Select(OrganizedView.Stayed);
  }

  // Drives

  readonly string systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
  IReadOnlyList<LocalDrive> drives = Array.Empty<LocalDrive>();
  string shownDrive = "";
  int lastListing;

  void WatchDrives() => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(OnWindowMessage);

  IntPtr OnWindowMessage(IntPtr window, int message, IntPtr change, IntPtr about, ref bool isHandled)
  {
    // Windows waits for the answer, so the work comes after it.
    if (message == DriveChange.Message && DriveChange.TryRead(change, about, out var gone))
      Dispatcher.BeginInvoke(new Action(() =>
      {
        // The same stick may be back before the drives are listed again, and what was read of it stopped halfway.
        drives = drives.Where(drive => !gone.Any(root => AreSame(root, drive.Root))).ToList();
        foreach (string root in gone) Forget(root);
        _ = ListDrivesAsync();
      }));
    return IntPtr.Zero;
  }

  void ShowDrives(string selected)
  {
    shownDrive = selected;
    // Many drives take a second line instead of running out of the window.
    driveList.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
    _ = ListDrivesAsync();
  }

  async Task ListDrivesAsync()
  {
    int listing = ++lastListing;
    IReadOnlyList<LocalDrive> found;
    try { found = await Task.Run(listDrives); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return; }
    if (listing != lastListing || closing.IsCancellationRequested) return;

    var before = drives;
    drives = found;
    for (int position = 0; position < found.Count; position++) ShowDrive(found[position], position);
    foreach (var drive in before.Where(drive => !found.Any(drive.IsSameVolume))) Forget(drive.Root);
  }

  // A drive that stays keeps its button, and with it the keyboard focus.
  void ShowDrive(LocalDrive drive, int position)
  {
    var choice = ChoiceOf(drive.Root);
    if (choice is null)
    {
      choice = new RadioButton { Tag = drive.Root, GroupName = "Drives", Style = (Style)FindResource("Drive"), Margin = new Thickness(6, 2, 0, 2), IsChecked = IsShown(drive.Root) };
      choice.Checked += async (_, _) =>
      {
        if (!IsShown(drive.Root)) await ScanAsync(drive.Root);
      };
      driveList.Items.Insert(Math.Min(position, driveList.Items.Count), choice);
    }
    var item = new DriveItem(drive);
    (choice.Content, choice.ToolTip) = (item.Label(), item.Spoken);
    AutomationProperties.SetName(choice, item.Spoken);
  }

  RadioButton? ChoiceOf(string root) => driveList.Items.Cast<RadioButton>().FirstOrDefault(choice => AreSame((string)choice.Tag, root));

  bool IsShown(string root) => AreSame(root, shownDrive);

  static bool AreSame(string root, string other) => string.Equals(root, other, StringComparison.OrdinalIgnoreCase);

  // Drops what was read of a drive that is gone, or that now has something else in it.
  void Forget(string root)
  {
    finishedScans.Remove(root);
    bool isThere = drives.Any(drive => AreSame(drive.Root, root));
    if (!isThere && ChoiceOf(root) is { } choice) driveList.Items.Remove(choice);
    if (IsShown(root)) _ = ScanAsync(isThere ? root : systemRoot);
  }

  async Task ScanAsync(string root)
  {
    shownDrive = root;
    if (ChoiceOf(root) is { } choice) choice.IsChecked = true;
    scanning.Cancel();
    scanning = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
    var cancel = scanning.Token;
    if (!finishedScans.TryGetValue(root, out var scan))
    {
      string name = root.TrimEnd('\\');
      void Tell(string text, string detail)
      {
        diskView.ShowProgress(text, detail);
        largestView.ShowProgress(text, detail);
      }
      Tell($"Reading {name}", "");
      _ = ListDrivesAsync();
      try
      {
        var running = await Task.Run(() => openDrive(root));
        if (cancel.IsCancellationRequested) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) =>
        {
          if (!cancel.IsCancellationRequested && running.Root.FileCount > 0) Tell($"Reading {name}", $"{Wording.Files(running.Root.FileCount)} so far");
        };
        timer.Start();
        try { await Task.Run(() => running.Run(cancel)); }
        finally { timer.Stop(); }
        if (cancel.IsCancellationRequested) return;
        finishedScans[root] = scan = running;
      }
      catch (Exception error) when (error is IOException or UnauthorizedAccessException)
      {
        if (!cancel.IsCancellationRequested) Tell($"{name} could not be read", error.Message);
        return;
      }
    }
    largestView.Show(scan.LargestFiles());
    await diskView.ShowAsync(scan);
  }

  // Window

  void OnTabChecked(object sender, RoutedEventArgs change)
  {
    if (organizedView is null) return;
    // The largest files are part of Disk space, so choosing them goes there.
    if (sender == largestTab) diskTab.IsChecked = true;
    ShowViews();
    ShowUndo();
    _ = ShowOpenTabAsync();
  }

  void ShowViews()
  {
    static Visibility When(bool isShown) => isShown ? Visibility.Visible : Visibility.Collapsed;
    bool isDisk = diskTab.IsChecked == true, isLargest = largestTab.IsChecked == true;
    bool isOrganized = organizedTab.IsChecked == true, isDuplicates = duplicatesTab.IsChecked == true;
    diskView.Visibility = isDisk && !isLargest ? Visibility.Visible : Visibility.Hidden;
    largestView.Visibility = When(isDisk && isLargest);
    organizedView.Visibility = When(isOrganized && isListed);
    duplicatesView.Visibility = When(isDuplicates);
    filingView.Visibility = When(filingTab.IsChecked == true);
    pcView.Visibility = When(pcTab.IsChecked == true);
    diskBar.Visibility = driveList.Visibility = When(isDisk);
    nextButton.Visibility = When(isOrganized || isDuplicates);
    nextButton.Content = isOrganized ? "Next: Duplicates" : "Next: Filing";
    // Away from Organized the screen has its own main button, so this one steps back.
    organizeButton.Style = (Style)FindResource(isOrganized ? "PrimaryAction" : "Action");
  }

  void OnNext(object sender, RoutedEventArgs click)
  {
    var next = organizedTab.IsChecked == true ? duplicatesTab : filingTab;
    next.IsChecked = true;
    // The button may be gone on the next step, and keyboard focus must not go with it.
    next.Focus();
  }

  void OnShowRequested(string path)
  {
    try { organizer?.ShowInExplorer(path); }
    catch (Win32Exception error) { Say("Explorer could not be opened", error.Message); }
  }

  protected override async void OnPreviewKeyDown(KeyEventArgs press)
  {
    base.OnPreviewKeyDown(press);
    if (press.Key != Key.F5) return;
    if (pcTab.IsChecked == true)
    {
      press.Handled = true;
      await pcView.RefreshAsync();
      return;
    }
    if (shownDrive.Length == 0) return;
    press.Handled = true;
    finishedScans.Remove(shownDrive);
    await ScanAsync(shownDrive);
  }

  protected override void OnClosing(CancelEventArgs request)
  {
    base.OnClosing(request);
    filingView.Commit();
    closing.Cancel();
    request.Cancel = isCloseWanted = isMoving;
  }

  protected override void OnClosed(EventArgs closed)
  {
    base.OnClosed(closed);
    organizer?.Dispose();
    assistant.Dispose();
  }
}
