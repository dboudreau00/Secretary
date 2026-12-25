using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Secretary.Core;

namespace Secretary.Interface;

sealed class LargeFileItem
{
  readonly LargeFile file;
  public LargeFileItem(LargeFile file) => this.file = file;

  public string Path => file.Path;
  public string Name => file.Path.Substring(file.Path.LastIndexOf('\\') + 1);
  public string Folder => file.Path.Substring(0, Math.Max(@"C:\".Length, file.Path.LastIndexOf('\\')));
  public string Type => FileKinds.Label(file.Kind);
  public string SizeText => Wording.Bytes(file.Size);
  public string Changed => file.Changed == default ? "" : file.Changed.ToLocalTime().ToString("d MMM yyyy");
  public Brush Brush => Theme.KindBrush(file.Kind);
  public string Spoken => $"{Name}, {SizeText}, {Type}, in {Folder}";
}

partial class LargestView : UserControl
{
  IReadOnlyList<LargeFile> shown = Array.Empty<LargeFile>();

  public LargestView()
  {
    InitializeComponent();
    Theme.Changed += Repaint;
  }

  public event Action<string>? ShowRequested;

  public void Show(IReadOnlyList<LargeFile> largest)
  {
    shown = largest;
    (progressText.Text, progressCount.Text) = (largest.Count == 0 ? "No files" : "", "");
    Repaint();
  }

  public void ShowProgress(string text, string count)
  {
    shown = Array.Empty<LargeFile>();
    (progressText.Text, progressCount.Text) = (text, count);
    Repaint();
  }

  void Repaint() => files.ItemsSource = shown.Select(file => new LargeFileItem(file)).ToList();

  void ShowSelected()
  {
    if (files.SelectedItem is LargeFileItem file) ShowRequested?.Invoke(file.Path);
  }

  void OnShow(object sender, RoutedEventArgs click) => ShowSelected();

  void OnCopy(object sender, RoutedEventArgs click)
  {
    if (files.SelectedItem is LargeFileItem file) Clipboard.SetDataObject(file.Path, copy: true);
  }

  void OnDoubleClick(object sender, MouseButtonEventArgs click)
  {
    if ((click.OriginalSource as FrameworkElement)?.DataContext is LargeFileItem) ShowSelected();
  }

  void OnKeyDown(object sender, KeyEventArgs press)
  {
    if (press.Key == Key.Enter) ShowSelected();
  }
}
