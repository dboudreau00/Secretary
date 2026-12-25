using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Secretary.Core;

namespace Secretary.Interface;

// One row in a column: a folder, a file, or the sum of what is too small to list.
sealed class RowItem
{
  const string FolderGlyph = "\uE8B7", FileGlyph = "\uE7C3", ClosedGlyph = "\uE72E", SumGlyph = "\uE712";

  RowItem(string name, string? path, long size, long[] sizes, string glyph, FolderNode parent)
  {
    (Name, Path, Size, Sizes, Glyph, Parent) = (name, path, size, sizes, glyph, parent);
  }

  public string Name { get; }
  public string? Path { get; }
  public long Size { get; }
  public long[] Sizes { get; }
  public string Glyph { get; }
  public FolderNode Parent { get; }
  public FolderNode? Folder { get; private set; }
  public string Note { get; private set; } = "";
  public bool CanOpen => Folder is { IsUnreadable: false };
  public long Whole => Parent.Size;
  public string SizeText => Wording.Bytes(Size);
  public string Spoken => $"{Name}, {SizeText}, {Wording.Percent(Size, Whole)}{(CanOpen ? ", folder" : "")}";

  public static RowItem Of(FolderNode folder, FolderNode parent) =>
    new(folder.Name, folder.Path, folder.Size, folder.SizesByKind(), folder.IsUnreadable ? ClosedGlyph : FolderGlyph, parent)
    { Folder = folder, Note = folder.IsUnreadable ? "Windows denied access" : Wording.Files(folder.FileCount) };

  public static RowItem Of(FileItem file, FolderNode parent) =>
    new(file.Name, PathText.Join(parent.Path, file.Name), file.Size, Only(file.Kind, file.Size), FileGlyph, parent)
    { Note = $"Changed {Wording.When(file.Changed)}" };

  public static RowItem Of(DiskScan drive) =>
    new(drive.Root.Name.TrimEnd('\\'), drive.Root.Path, drive.Used, WithReserved(drive), "\uEDA2", drive.Root) { Note = Wording.Files(drive.Root.FileCount) };

  public static RowItem Rest(IReadOnlyCollection<RowItem> rows, FolderNode parent) =>
    new($"{rows.Count:N0} smaller items", null, rows.Sum(row => row.Size),
      Enumerable.Range(0, FileKinds.Count).Select(kind => rows.Sum(row => row.Sizes[kind])).ToArray(), SumGlyph, parent);

  public static RowItem Reserved(DiskScan drive) =>
    new("Used by the file system", null, drive.Reserved, Only(FileKind.Other, drive.Reserved), SumGlyph, drive.Root);

  public static long[] WithReserved(DiskScan drive)
  {
    long[] sizes = drive.Root.SizesByKind();
    sizes[(int)FileKind.Other] += drive.Reserved;
    return sizes;
  }

  static long[] Only(FileKind kind, long size)
  {
    var sizes = new long[FileKinds.Count];
    sizes[(int)kind] = size;
    return sizes;
  }
}

sealed class ColumnItem : INotifyPropertyChanged
{
  const int MostRows = 400;

  RowItem? selected;

  ColumnItem(FolderNode folder, List<RowItem> rows, bool isRaised) => (Folder, Rows, IsRaised) = (folder, rows, isRaised);

  public FolderNode Folder { get; }
  public List<RowItem> Rows { get; }
  public bool IsRaised { get; }

  public event Action<ColumnItem, RowItem>? RowChosen;
  public event PropertyChangedEventHandler? PropertyChanged;

  // Set by the list. Use Preselect to mark a row without opening it.
  public RowItem? Selected
  {
    get => selected;
    set
    {
      if (value is null || value == selected) return;
      selected = value;
      RowChosen?.Invoke(this, value);
    }
  }

  public void Preselect(RowItem? row)
  {
    selected = row;
    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
  }

  // Reads the folder's files from disk, so call it off the interface thread.
  public static ColumnItem Load(FolderNode folder, DiskScan drive, bool isRaised)
  {
    var rows = folder.Folders.Select(child => RowItem.Of(child, folder)).ToList();
    rows.AddRange(FolderContents.ReadFiles(folder.Path).Select(file => RowItem.Of(file, folder)));
    if (folder == drive.Root && drive.Reserved > 0) rows.Add(RowItem.Reserved(drive));
    rows = rows.OrderByDescending(row => row.Size).ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    if (rows.Count > MostRows)
    {
      var rest = rows.Skip(MostRows).ToList();
      rows.RemoveRange(MostRows, rest.Count);
      rows.Add(RowItem.Rest(rest, folder));
    }
    return new ColumnItem(folder, rows, isRaised);
  }
}

sealed class KindItem
{
  public KindItem(FileKind kind, long size) => (Kind, Size) = (kind, size);

  public FileKind Kind { get; }
  public long Size { get; }
  public string Label => FileKinds.Label(Kind);
  public string SizeText => Wording.Bytes(Size);
  public System.Windows.Media.Brush Brush => Theme.KindBrush(Kind);

  public static IEnumerable<KindItem> From(long[] sizes) =>
    sizes.Select((size, kind) => new KindItem((FileKind)kind, size)).Where(item => item.Size > 0);
}

// One drive to choose: its letter and name, and how much of it is free.
sealed class DriveItem
{
  const string InternalGlyph = "\uEDA2", RemovableGlyph = "\uE88E";
  const double LongestName = 130;

  readonly LocalDrive drive;
  public DriveItem(LocalDrive drive) => this.drive = drive;

  string Kind => drive.IsRemovable ? "Removable drive" : "Internal drive";
  string Name => $"{drive.Letter} {(drive.Label.Length == 0 ? Kind : drive.Label)}";
  string Space => $"{Wording.Bytes(drive.Free)} free of {Wording.Bytes(drive.Capacity)}";
  public string Spoken => drive.Label.Length == 0 ? $"{Name}, {Space}" : $"{Name}, {Kind.ToLowerInvariant()}, {Space}";

  public UIElement Label()
  {
    static Style Look(string key) => (Style)Application.Current.FindResource(key);
    var text = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
    text.Children.Add(new TextBlock { Text = Name, MaxWidth = LongestName, HorizontalAlignment = HorizontalAlignment.Left, TextTrimming = TextTrimming.CharacterEllipsis });
    text.Children.Add(new TextBlock { Text = Space, FontSize = 11, Style = Look("Soft") });
    var label = new StackPanel { Orientation = Orientation.Horizontal };
    label.Children.Add(new TextBlock { Text = drive.IsRemovable ? RemovableGlyph : InternalGlyph, FontSize = 16, Style = Look("Icon") });
    label.Children.Add(text);
    return label;
  }
}
