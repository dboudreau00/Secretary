using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Secretary.Core;

namespace Secretary.Interface;

partial class DiskView : UserControl
{
  // The view opens along the heaviest folders for as long as one of them clearly stands out.
  const double StandsOut = 0.35;
  const double CornerRadius = 8;
  const double NarrowestColumn = 245;

  public static readonly DependencyProperty ColumnWidthProperty =
    DependencyProperty.Register(nameof(ColumnWidth), typeof(double), typeof(DiskView), new PropertyMetadata(NarrowestColumn));

  readonly ObservableCollection<ColumnItem> columns = new();
  DiskScan? drive;
  RowItem? shown;
  int lastRequest;

  public DiskView()
  {
    InitializeComponent();
    columnList.ItemsSource = columns;
    columnFrame.SizeChanged += (_, _) =>
    {
      columnFrame.Clip = new RectangleGeometry(new Rect(columnFrame.RenderSize), CornerRadius, CornerRadius);
      ColumnWidth = columnFrame.ActualWidth / VisibleColumns;
      ScrollToEnd();
    };
    Theme.Changed += Repaint;
  }

  public event Action<string>? ShowRequested;

  // Always a whole number of columns, so none is cut off.
  public double ColumnWidth { get => (double)GetValue(ColumnWidthProperty); set => SetValue(ColumnWidthProperty, value); }

  int VisibleColumns => Math.Max(1, (int)(columnFrame.ActualWidth / NarrowestColumn));

  public void ShowProgress(string text, string count)
  {
    // What is still loading belongs to the drive shown before.
    lastRequest++;
    (drive, shown) = (null, null);
    progressText.Text = text;
    progressCount.Text = count;
    columns.Clear();
    (usage.Text, usageBar.Sizes, legend.ItemsSource) = ("", null, null);
    progress.Visibility = Visibility.Visible;
    details.Visibility = Visibility.Hidden;
  }

  public async Task ShowAsync(DiskScan scan)
  {
    int request = ++lastRequest;
    int longest = VisibleColumns;
    var trail = await Task.Run(() => LoadTrail(scan, longest));
    if (request != lastRequest) return;

    drive = scan;
    progress.Visibility = Visibility.Collapsed;
    details.Visibility = Visibility.Visible;
    usage.Text = $"{scan.Root.Name.TrimEnd('\\')} {Wording.Bytes(scan.Used)} used, {Wording.Bytes(scan.Free)} free";
    (usageBar.Whole, usageBar.Sizes) = (scan.Capacity, RowItem.WithReserved(scan));
    columns.Clear();
    foreach (var column in trail) AddColumn(column);
    ShowDetails(trail.Select(column => column.Selected).LastOrDefault(row => row is not null) ?? RowItem.Of(scan));
    Repaint();
    ScrollToEnd();
  }

  static List<ColumnItem> LoadTrail(DiskScan scan, int longest)
  {
    var trail = new List<ColumnItem> { ColumnItem.Load(scan.Root, scan, isRaised: false) };
    while (trail.Count < longest)
    {
      var last = trail[trail.Count - 1];
      var heaviest = last.Rows.FirstOrDefault(row => row.CanOpen);
      if (heaviest is null || heaviest.Size < last.Folder.Size * StandsOut || heaviest != last.Rows[0]) break;
      last.Preselect(heaviest);
      trail.Add(ColumnItem.Load(heaviest.Folder!, scan, !last.IsRaised));
    }
    return trail;
  }

  void Repaint()
  {
    if (drive is null) return;
    legend.ItemsSource = KindItem.From(RowItem.WithReserved(drive)).ToList();
    if (shown is not null) ShowDetails(shown);
  }

  void AddColumn(ColumnItem column)
  {
    column.RowChosen += (chosen, row) => _ = OpenAsync(chosen, row);
    columns.Add(column);
  }

  async Task OpenAsync(ColumnItem column, RowItem row)
  {
    ShowDetails(row);
    int request = ++lastRequest, position = columns.IndexOf(column);
    bool isOpen = position + 1 < columns.Count && columns[position + 1].Folder == row.Folder;
    int kept = isOpen ? position + 2 : position + 1;
    while (columns.Count > kept) columns.RemoveAt(columns.Count - 1);
    if (isOpen) columns[position + 1].Preselect(null);
    if (isOpen || !row.CanOpen || drive is not { } scan) return;

    var next = await Task.Run(() => ColumnItem.Load(row.Folder!, scan, !column.IsRaised));
    if (request != lastRequest) return;
    AddColumn(next);
    ScrollToEnd();
  }

  void ScrollToEnd() => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(scroller.ScrollToRightEnd));

  void ShowDetails(RowItem row)
  {
    shown = row;
    bool isDrive = drive is not null && row.Path == drive.Root.Path;
    detailName.Text = row.Name;
    detailPath.Text = row.Path;
    detailPath.Visibility = row.Path is null || isDrive ? Visibility.Collapsed : Visibility.Visible;
    detailSize.Text = row.SizeText;
    detailShare.Text = drive is null || isDrive ? "" : $"{Wording.Percent(row.Size, drive.Used)} of the used space on {drive.Root.Name.TrimEnd('\\')}";
    detailShare.Visibility = detailShare.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    detailNote.Text = row.Note;
    detailKinds.ItemsSource = KindItem.From(row.Sizes).OrderByDescending(kind => kind.Size).ToList();
    showButton.Visibility = row.Path is null ? Visibility.Collapsed : Visibility.Visible;
  }

  static ColumnItem? ColumnOf(object sender) => (sender as FrameworkElement)?.DataContext as ColumnItem;

  // Clicking the row that is already open goes back to it.
  void OnRowClick(object sender, MouseButtonEventArgs click)
  {
    if (ColumnOf(sender) is { Selected: { } row } column && row != shown && RowUnder(click) == row) _ = OpenAsync(column, row);
  }

  void OnRowDoubleClick(object sender, MouseButtonEventArgs click)
  {
    if (RowUnder(click) is { Path: { } path }) ShowRequested?.Invoke(path);
  }

  static RowItem? RowUnder(MouseEventArgs mouse) => (mouse.OriginalSource as FrameworkElement)?.DataContext as RowItem;

  void OnColumnPreviewKeyDown(object sender, KeyEventArgs press)
  {
    if (ColumnOf(sender) is not { } column || press.Key is not (Key.Left or Key.Right)) return;
    int position = columns.IndexOf(column) + (press.Key == Key.Right ? 1 : -1);
    press.Handled = true;
    if (position < 0 || position >= columns.Count || columns[position].Rows.Count == 0) return;
    if (press.Key == Key.Right && columns[position].Selected is null) columns[position].Preselect(columns[position].Rows[0]);
    FocusColumn(position);
    _ = OpenAsync(columns[position], columns[position].Selected!);
  }

  void OnColumnKeyDown(object sender, KeyEventArgs press)
  {
    if (press.Key == Key.Enter && ColumnOf(sender)?.Selected?.Path is { } path) ShowRequested?.Invoke(path);
  }

  void FocusColumn(int position)
  {
    columnList.UpdateLayout();
    var presenter = (ContentPresenter)columnList.ItemContainerGenerator.ContainerFromIndex(position);
    var list = (ListBox)presenter.ContentTemplate.FindName("List", presenter);
    list.ScrollIntoView(list.SelectedItem);
    list.UpdateLayout();
    (list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) as ListBoxItem)?.Focus();
  }

  void OnShowSelected(object sender, RoutedEventArgs click)
  {
    if (ColumnOf(sender)?.Selected?.Path is { } path) ShowRequested?.Invoke(path);
  }

  void OnCopySelected(object sender, RoutedEventArgs click)
  {
    if (ColumnOf(sender)?.Selected?.Path is { } path) Clipboard.SetDataObject(path, copy: true);
  }

  void OnShowDetails(object sender, RoutedEventArgs click)
  {
    if (shown?.Path is { } path) ShowRequested?.Invoke(path);
  }
}
