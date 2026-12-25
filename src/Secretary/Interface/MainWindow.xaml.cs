using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Secretary.Core;

namespace Secretary.Interface;

partial class MainWindow : Window
{
  readonly Func<Organizer?> findOrganizer;
  readonly bool isPreview;
  readonly Func<string, DiskScan> openDrive;
  readonly AssistantClient assistant;
  readonly CancellationTokenSource closing = new();
  readonly Dictionary<string, DiskScan> finishedScans = new(StringComparer.OrdinalIgnoreCase);
  CancellationTokenSource scanning = new(), searching = new();
  Organizer? organizer;
  Plan plan = new();
  Run? latestRun;
  bool isMoving, isCloseWanted;
  // What the Duplicates and Filing tabs show is read when a tab is opened, and again after files moved.
  bool areCopiesStale = true, isFilingStale = true;
  int filingSearch;

  public MainWindow(Func<Organizer?> findOrganizer, bool isPreview, Func<string, DiskScan>? openDrive = null, AssistantClient? assistant = null)
  {
    (this.findOrganizer, this.isPreview, this.openDrive) = (findOrganizer, isPreview, openDrive ?? (root => new DiskScan(root)));
    this.assistant = assistant ?? new AssistantClient();
    InitializeComponent();
    var screen = SystemParameters.WorkArea;
    (MinWidth, MinHeight) = (Math.Min(MinWidth, screen.Width), Math.Min(MinHeight, screen.Height));
    (Width, Height) = (Math.Min(Width, screen.Width), Math.Min(Height, screen.Height));
    SourceInitialized += (_, _) => Theme.PaintTitleBar(this);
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
    organizeButton.Visibility = plan.Moves.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    organizedView.Show(organizer!, plan.Skipped, plan);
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
    organizeButton.Visibility = Visibility.Collapsed;
    organizedView.Show(organizer!, plan.Skipped, null);
    organizedView.SelectNewestRun();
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
    if (latestRun is null) Say("Nothing was moved", $"Every file in {Path.GetFileName(find.Path)} was left where it is.");
  });

  // Duplicates and filing

  async void OnSetAsideRequested(CopySet set) => await MoveAsync(async () =>
  {
    bool wasCurrent = !areCopiesStale;
    var copiesPlan = await Task.Run(() => organizer!.PlanCopies(set));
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

  void ShowDrives(string selected)
  {
    foreach (var drive in DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady))
    {
      var label = new StackPanel { Orientation = Orientation.Horizontal };
      label.Children.Add(new TextBlock { Text = drive.Name.TrimEnd('\\') });
      label.Children.Add(new TextBlock { Text = $"{Wording.Bytes(drive.TotalFreeSpace)} free", Margin = new Thickness(8, 0, 0, 0), Style = (Style)FindResource("Soft") });
      var choice = new RadioButton
      {
        Content = label, GroupName = "Drives", Style = (Style)FindResource("Drive"),
        IsChecked = string.Equals(drive.Name, selected, StringComparison.OrdinalIgnoreCase),
      };
      string root = drive.Name;
      choice.Checked += async (_, _) => await ScanAsync(root);
      driveList.Items.Add(choice);
    }
  }

  string shownDrive = "";

  async Task ScanAsync(string root)
  {
    shownDrive = root;
    scanning.Cancel();
    scanning = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
    var cancel = scanning.Token;
    if (!finishedScans.TryGetValue(root, out var scan))
    {
      string name = root.TrimEnd('\\');
      diskView.ShowProgress($"Reading {name}", "");
      largestView.Show(Array.Empty<LargeFile>());
      try
      {
        var running = openDrive(root);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) =>
        {
          if (!cancel.IsCancellationRequested && running.Root.FileCount > 0) diskView.ShowProgress($"Reading {name}", $"{Wording.Files(running.Root.FileCount)} so far");
        };
        timer.Start();
        try { await Task.Run(() => running.Run(cancel)); }
        finally { timer.Stop(); }
        if (cancel.IsCancellationRequested) return;
        finishedScans[root] = scan = running;
      }
      catch (Exception error) when (error is IOException or UnauthorizedAccessException)
      {
        diskView.ShowProgress($"{name} could not be read", error.Message);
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
    static Visibility When(bool isShown) => isShown ? Visibility.Visible : Visibility.Collapsed;
    diskView.Visibility = When(diskTab.IsChecked == true);
    largestView.Visibility = When(largestTab.IsChecked == true);
    organizedView.Visibility = When(organizedTab.IsChecked == true);
    duplicatesView.Visibility = When(duplicatesTab.IsChecked == true);
    filingView.Visibility = When(filingTab.IsChecked == true);
    driveList.Visibility = When(diskTab.IsChecked == true || largestTab.IsChecked == true);
    ShowUndo();
    _ = ShowOpenTabAsync();
  }

  void OnShowRequested(string path)
  {
    try { organizer?.ShowInExplorer(path); }
    catch (Win32Exception error) { Say("Explorer could not be opened", error.Message); }
  }

  protected override async void OnPreviewKeyDown(KeyEventArgs press)
  {
    base.OnPreviewKeyDown(press);
    if (press.Key != Key.F5 || shownDrive.Length == 0) return;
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
