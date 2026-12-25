using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Secretary.Core;

namespace Secretary.Interface;

// One copy of a file. The first copy's row also carries the file's name, size, count and action.
sealed class CopyItem
{
  readonly FileCopy copy;
  readonly bool isFirst;

  public CopyItem(CopySet set, FileCopy copy, bool isFirst, bool hasGap, Places places)
  {
    (Set, this.copy, this.isFirst, HasGap) = (set, copy, isFirst, hasGap);
    Folder = places.Shorten(System.IO.Path.GetDirectoryName(copy.Path)!);
  }

  public CopySet Set { get; }
  public bool HasGap { get; }
  public string Path => copy.Path;
  public string Folder { get; }
  public string Name => isFirst ? Set.Name : "";
  public string SizeText => isFirst ? Wording.Bytes(Set.Size) : "";
  public string CountText => isFirst ? Set.Copies.Count.ToString("N0") : "";
  public string Changed => DateTime.FromFileTimeUtc(Math.Max(0, copy.LastWrite)).ToLocalTime().ToString("d MMM yyyy");
  public bool IsSetAside => copy.State == CopyState.SetAside;
  public string State => copy.State switch { CopyState.Stays => "Stays", CopyState.SetAside => "Set aside", _ => "In a folder" };
  public string? Action => isFirst && Set.Movable > 0 ? $"Set aside {Wording.Copies(Set.Movable)}" : null;
  public string ActionSpoken => $"{Action} of {Set.Name}";
  public string Spoken => $"{Set.Name}, {Wording.Bytes(Set.Size)}, {Wording.Copies(Set.Copies.Count)}. In {Folder}, changed {Changed}. {State}";
}

partial class DuplicatesView : UserControl
{
  const double NarrowBelow = 1100 - 56;

  public DuplicatesView()
  {
    Fit(isNarrow: false);
    InitializeComponent();
    SizeChanged += (_, change) => Fit(change.NewSize.Width < NarrowBelow);
  }

  // A narrow window gives the name and the folder more of the row.
  void Fit(bool isNarrow)
  {
    void Set(string column, double wide, double narrow) => Resources[column + "Width"] = new GridLength(isNarrow ? narrow : wide);
    Set("Size", 86, 76);
    Set("Count", 84, 60);
    Set("Changed", 140, 110);
    Set("State", 134, 100);
    Set("Action", 162, 132);
    Resources["FolderInset"] = new Thickness(isNarrow ? 16 : 36, 0, 16, 0);
  }

  IReadOnlyList<CopySet> shown = Array.Empty<CopySet>();
  Places? places;

  public event Action<CopySet>? SetAsideRequested;
  public event Action<string>? ShowRequested;

  public void ShowProgress(string text, string count)
  {
    (progressText.Text, progressCount.Text) = (text, count);
    results.Visibility = Visibility.Collapsed;
    progress.Visibility = Visibility.Visible;
  }

  public void ShowProgress(CopyProgress search)
  {
    if (search.BytesToRead > 0) ShowProgress("Comparing large files", $"{Wording.Bytes(search.BytesRead)} of {Wording.Bytes(search.BytesToRead)}");
    else if (search.ToCompare > 0) ShowProgress("Comparing files", $"{search.Compared:N0} of {search.ToCompare:N0}");
    else ShowProgress("Looking for copies", search.Files == 0 ? "" : $"{Wording.Files(search.Files)} so far");
  }

  public void Show(IReadOnlyList<CopySet> sets, Places profile)
  {
    (shown, places) = (sets, profile);
    Show();
  }

  // After copies were set aside: the list without them, with no new search.
  public void Forget(ICollection<string> moved)
  {
    shown = shown.Select(set => set.Without(moved)).Where(set => set is not null).Select(set => set!).ToList();
    Show();
  }

  void Show()
  {
    var sets = shown;
    if (places is null) return;
    if (sets.Count == 0)
    {
      ShowProgress("No copies found", "");
      return;
    }
    title.Text = sets.Count == 1 ? "1 file has copies" : $"{sets.Count:N0} files have copies";
    total.Text = $"{Wording.Bytes(sets.Sum(set => set.Extra))} in copies";
    rows.ItemsSource = sets.SelectMany((set, number) =>
      set.Copies.Select((copy, index) => new CopyItem(set, copy, index == 0, index == 0 && number > 0, places))).ToList();
    progress.Visibility = Visibility.Collapsed;
    results.Visibility = Visibility.Visible;
  }

  void OnSetAside(object sender, RoutedEventArgs click)
  {
    if ((sender as FrameworkElement)?.DataContext is CopyItem item) SetAsideRequested?.Invoke(item.Set);
  }

  void OnShow(object sender, RoutedEventArgs click)
  {
    if (rows.SelectedItem is CopyItem item) ShowRequested?.Invoke(item.Path);
  }

  void OnCopyPath(object sender, RoutedEventArgs click)
  {
    if (rows.SelectedItem is CopyItem item) Clipboard.SetDataObject(item.Path, copy: true);
  }

  void OnDoubleClick(object sender, MouseButtonEventArgs click)
  {
    if (click.OriginalSource is FrameworkElement { DataContext: CopyItem item } && click.OriginalSource is not Button) ShowRequested?.Invoke(item.Path);
  }

  void OnKeyDown(object sender, KeyEventArgs press)
  {
    if (press.Key == Key.Enter && press.OriginalSource is ListBoxItem && rows.SelectedItem is CopyItem item) ShowRequested?.Invoke(item.Path);
  }
}
