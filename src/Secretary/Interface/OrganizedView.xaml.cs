using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Secretary.Core;

namespace Secretary.Interface;

partial class OrganizedView : UserControl
{
  public const string Planned = "Ready to organize", Stayed = "Left where they are", InFolders = "Already in a folder";

  Organizer? organizer;
  Plan? preview;
  IReadOnlyList<SkippedFile> skipped = Array.Empty<SkippedFile>();
  IReadOnlyList<FolderFind>? finds;
  bool isRefreshing;
  // Kept while the program runs, so a file that was unticked stays unticked when the list is read again.
  readonly HashSet<string> unticked = new(StringComparer.OrdinalIgnoreCase);

  public OrganizedView() => InitializeComponent();

  // What would move if the user pressed the button now.
  public IReadOnlyList<PlannedMove> Chosen =>
    preview?.Moves.Where(move => !unticked.Contains(move.Source)).ToList() ?? (IReadOnlyList<PlannedMove>)Array.Empty<PlannedMove>();

  public event Action? ChoiceChanged;

  public event Action<Run, IReadOnlyList<MoveRecord>>? UndoRequested;
  public event Action<FolderFind>? FolderRequested;
  public event Action<string>? ShowRequested;

  public void Show(Organizer source, IReadOnlyList<SkippedFile> skippedFiles, Plan? previewPlan)
  {
    (organizer, skipped, preview) = (source, skippedFiles, previewPlan);
    Refresh();
  }

  public void ShowFinds(IReadOnlyList<FolderFind> found)
  {
    finds = found;
    Refresh();
  }

  public void RemoveFind(FolderFind find) => ShowFinds(finds!.Where(other => other != find).ToList());

  public void Select(string title)
  {
    sections.SelectedItem = sections.Items.Cast<SectionItem>().FirstOrDefault(section => section.Title == title) ?? sections.SelectedItem;
  }

  public void SelectNewestRun() => sections.SelectedItem = sections.Items.Cast<SectionItem>().FirstOrDefault(section => section.Run is not null) ?? sections.SelectedItem;

  public void Refresh()
  {
    if (organizer is null) return;
    var places = organizer.Places;
    // A section with nothing in it is left out.
    var list = new List<SectionItem>();
    if (preview is { Moves.Count: > 0 })
      list.Add(new SectionItem(Planned, preview.Moves.Count, ByDestination(preview.Moves.Select((move, number) => Choosable(new MoveRecord(number, move), places)))));
    list.AddRange(organizer.History.Runs.Select(run =>
      new SectionItem(Wording.When(run.StartedUtc), run.Records.Count, ByDestination(run.Records.Select(record => new MoveItem(run, record, places))), run)));
    int moved = list.Count;
    if (skipped.Count > 0)
      list.Add(new SectionItem(Stayed, skipped.Count, skipped.Select(file => new SkippedItem(file, places)).ToList()));
    if (finds is { Count: > 0 })
      list.Add(new SectionItem(InFolders, finds.Sum(find => find.Documents + find.Installers), finds.Select(find => new FindItem(find, places)).ToList()));
    if (moved > 0 && list.Count > moved) list[moved].IsSetApart = true;

    var selected = sections.SelectedItem as SectionItem;
    isRefreshing = true;
    sections.ItemsSource = list;
    sections.SelectedItem = list.FirstOrDefault(section => section.Run is not null ? section.Run == selected?.Run : section.Title == selected?.Title) ?? list.FirstOrDefault();
    isRefreshing = false;
    ShowSection();
  }

  MoveItem Choosable(MoveRecord record, Places places)
  {
    var item = new MoveItem(null, record, places, unticked);
    item.PropertyChanged += (_, _) =>
    {
      ShowSectionAction();
      ChoiceChanged?.Invoke();
    };
    return item;
  }

  // Failures first, then by where the files went, so each folder's files sit together.
  static IReadOnlyList<object> ByDestination(IEnumerable<MoveItem> items) => items
    .OrderBy(item => item.Record.State != MoveState.Failed)
    .ThenBy(item => item.To, StringComparer.CurrentCultureIgnoreCase)
    .ToList();

  void OnSectionChanged(object sender, SelectionChangedEventArgs change)
  {
    if (!isRefreshing && change.OriginalSource == sections) ShowSection();
  }

  void ShowSection()
  {
    var section = sections.SelectedItem as SectionItem;
    sections.Visibility = sections.HasItems ? Visibility.Visible : Visibility.Collapsed;
    sectionTitle.Text = section is null ? "" : section.Run is null ? section.Title : $"Organized {char.ToLower(section.Title[0])}{section.Title.Substring(1)}";
    rows.ItemsSource = section?.Rows;
    ShowSectionAction();
    var first = section?.Rows.FirstOrDefault();
    skippedHeadings.Visibility = first is SkippedItem ? Visibility.Visible : Visibility.Collapsed;
    findHeadings.Visibility = first is FindItem ? Visibility.Visible : Visibility.Collapsed;
    empty.Text = first is null ? "Nothing to organize" : "";
  }

  // One button: it undoes a whole run, or ticks and unticks the whole list.
  void ShowSectionAction()
  {
    var section = sections.SelectedItem as SectionItem;
    bool isPlanned = section?.Title == Planned;
    sectionAction.Content = !isPlanned ? "Undo all" : section!.Rows.Cast<MoveItem>().All(item => item.IsIncluded) ? "Untick all" : "Tick all";
    sectionAction.Visibility = isPlanned || section?.Run is { DoneCount: > 0 } ? Visibility.Visible : Visibility.Collapsed;
  }

  void OnSectionAction(object sender, RoutedEventArgs click)
  {
    if (sections.SelectedItem is not SectionItem section) return;
    if (section.Run is { } run) UndoRequested?.Invoke(run, run.Records);
    else if (section.Title == Planned)
    {
      var items = section.Rows.Cast<MoveItem>().ToList();
      bool include = !items.All(item => item.IsIncluded);
      foreach (var item in items) item.IsIncluded = include;
    }
  }

  void OnUndoOne(object sender, RoutedEventArgs click) => Undo((sender as FrameworkElement)?.DataContext);

  // Ctrl+Z on the selected row, for the keyboard.
  void OnUndoSelected(object sender, ExecutedRoutedEventArgs command) => Undo(rows.SelectedItem);

  void Undo(object? row)
  {
    if (row is MoveItem { CanUndo: true, Run: { } run } item) UndoRequested?.Invoke(run, new[] { item.Record });
  }

  void OnReviewFolder(object sender, RoutedEventArgs click)
  {
    if ((sender as FrameworkElement)?.DataContext is FindItem item) FolderRequested?.Invoke(item.Find);
  }

  static string? PathOf(object? item) => item switch
  {
    MoveItem move => move.CurrentPath,
    SkippedItem file => file.CurrentPath,
    FindItem find => find.CurrentPath,
    _ => null,
  };

  void OnRowDoubleClick(object sender, MouseButtonEventArgs click)
  {
    if (PathOf((click.OriginalSource as FrameworkElement)?.DataContext) is { } path) ShowRequested?.Invoke(path);
  }

  void OnRowKeyDown(object sender, KeyEventArgs press)
  {
    if (press.Key == Key.Space && press.OriginalSource is ListBoxItem && rows.SelectedItem is MoveItem { CanChoose: true } item)
    {
      item.IsIncluded = !item.IsIncluded;
      press.Handled = true;
      return;
    }
    if (press.Key == Key.Enter && press.OriginalSource is ListBoxItem && PathOf(rows.SelectedItem) is { } path) ShowRequested?.Invoke(path);
  }
}
