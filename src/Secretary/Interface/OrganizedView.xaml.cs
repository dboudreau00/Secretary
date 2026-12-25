using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Secretary.Core;

namespace Secretary.Interface;

partial class OrganizedView : UserControl
{
  public const string Planned = "Would be organized", Stayed = "Left where they are", InFolders = "Already in a folder";

  Organizer? organizer;
  Plan? preview;
  IReadOnlyList<SkippedFile> skipped = Array.Empty<SkippedFile>();
  IReadOnlyList<FolderFind>? finds;
  bool isRefreshing;

  public OrganizedView() => InitializeComponent();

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
    var list = new List<SectionItem>();
    if (preview is not null)
      list.Add(new SectionItem(Planned, preview.Moves.Count, preview.Moves.Select((move, number) => new MoveItem(null, new MoveRecord(number, move), places)).ToList()));
    list.AddRange(organizer.History.Runs.Select(run =>
      new SectionItem(Wording.When(run.StartedUtc), run.Records.Count, run.Records.Select(record => new MoveItem(run, record, places)).ToList(), run)));
    list.Add(new SectionItem(Stayed, skipped.Count, skipped.Select(file => new SkippedItem(file, places)).ToList()));
    if (finds is not null)
      list.Add(new SectionItem(InFolders, finds.Sum(find => find.Documents + find.Installers), finds.Select(find => new FindItem(find, places)).ToList()));

    var selected = sections.SelectedItem as SectionItem;
    isRefreshing = true;
    sections.ItemsSource = list;
    sections.SelectedItem = list.FirstOrDefault(section => section.Run is not null ? section.Run == selected?.Run : section.Title == selected?.Title) ?? list[0];
    isRefreshing = false;
    ShowSection();
  }

  void OnSectionChanged(object sender, SelectionChangedEventArgs change)
  {
    if (!isRefreshing && change.OriginalSource == sections) ShowSection();
  }

  void ShowSection()
  {
    if (sections.SelectedItem is not SectionItem section) return;
    sectionTitle.Text = section.Run is null ? section.Title : $"Organized {char.ToLower(section.Title[0])}{section.Title.Substring(1)}";
    sectionAction.Visibility = section.Run is { DoneCount: > 0 } ? Visibility.Visible : Visibility.Collapsed;
    rows.ItemsSource = section.Rows;
    var first = section.Rows.FirstOrDefault();
    moveHeadings.Visibility = first is MoveItem ? Visibility.Visible : Visibility.Collapsed;
    skippedHeadings.Visibility = first is SkippedItem ? Visibility.Visible : Visibility.Collapsed;
    findHeadings.Visibility = first is FindItem ? Visibility.Visible : Visibility.Collapsed;
    empty.Text = section.Rows.Count > 0 ? "" : "Nothing here";
  }

  void OnUndoAll(object sender, RoutedEventArgs click)
  {
    if (sections.SelectedItem is SectionItem { Run: { } run }) UndoRequested?.Invoke(run, run.Records);
  }

  void OnUndoOne(object sender, RoutedEventArgs click)
  {
    if ((sender as FrameworkElement)?.DataContext is MoveItem { Run: { } run } item) UndoRequested?.Invoke(run, new[] { item.Record });
  }

  void OnOrganizeFolder(object sender, RoutedEventArgs click)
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
    if (press.Key == Key.Enter && press.OriginalSource is ListBoxItem && PathOf(rows.SelectedItem) is { } path) ShowRequested?.Invoke(path);
  }
}
