using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Secretary.Core;

namespace Secretary.Interface;

// One copy of a file. The first copy's row also carries the file's name, size and action.
sealed class CopyItem
{
  readonly FileCopy copy;
  readonly bool isFirst;

  public CopyItem(CopySet set, FileCopy copy, bool isFirst, bool hasGap, Places places)
  {
    (Set, this.copy, this.isFirst, HasGap) = (set, copy, isFirst, hasGap);
    // A copy under another name shows it, so two copies in one folder can be told apart.
    string folder = places.Shorten(System.IO.Path.GetDirectoryName(copy.Path)!), name = System.IO.Path.GetFileName(copy.Path);
    Where = string.Equals(name, set.Name, StringComparison.OrdinalIgnoreCase) ? folder : System.IO.Path.Combine(folder, name);
  }

  public CopySet Set { get; }
  public bool HasGap { get; }
  public string Path => copy.Path;
  public string Where { get; }
  public string Name => isFirst ? Set.Name : "";
  public string SizeText => isFirst ? Wording.Bytes(Set.Size) : "";
  public bool IsSetAside => copy.State == CopyState.SetAside;
  public string State => IsSetAside ? "Set aside" : "Stays";
  // A tick or an arrow.
  public string Mark => IsSetAside ? "\uE72A" : "\uE73E";
  public string? Action => isFirst && Set.Movable > 0 ? $"Set aside {Wording.Copies(Set.Movable)}" : null;
  public string ActionSpoken => $"{Action} of {Set.Name}";
  public string Spoken => $"{Set.Name}, {Wording.Bytes(Set.Size)}, {Wording.Copies(Set.Copies.Count)}. In {Where}. {State}";
}

partial class DuplicatesView : UserControl
{
  public DuplicatesView() => InitializeComponent();

  IReadOnlyList<CopySet> shown = Array.Empty<CopySet>();
  Places? places;

  public event Action<IReadOnlyList<CopySet>>? SetAsideRequested;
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
    int movable = sets.Sum(set => set.Movable);
    allButton.Content = $"Set aside {Wording.Copies(movable)}";
    allButton.Visibility = movable > 0 ? Visibility.Visible : Visibility.Collapsed;
    rows.ItemsSource = sets.SelectMany((set, number) =>
      set.Copies.Select((copy, index) => new CopyItem(set, copy, index == 0, index == 0 && number > 0, places))).ToList();
    progress.Visibility = Visibility.Collapsed;
    results.Visibility = Visibility.Visible;
  }

  void OnSetAside(object sender, RoutedEventArgs click)
  {
    if ((sender as FrameworkElement)?.DataContext is CopyItem item) SetAsideRequested?.Invoke(new[] { item.Set });
  }

  void OnSetAsideAll(object sender, RoutedEventArgs click) => SetAsideRequested?.Invoke(shown.Where(set => set.Movable > 0).ToList());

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
