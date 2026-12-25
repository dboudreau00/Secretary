using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Secretary.Core;

namespace Secretary.Interface;

partial class PcView : UserControl
{
  PcReport? shown;
  bool isReading;

  public PcView()
  {
    InitializeComponent();
    bar.SizeChanged += (_, _) => bar.Clip = new RectangleGeometry(new Rect(bar.RenderSize), bar.ActualHeight / 2, bar.ActualHeight / 2);
    IsVisibleChanged += async (_, _) =>
    {
      if (IsVisible && shown is null) await ReadAsync();
    };
    Theme.Changed += () =>
    {
      if (shown is not null) Show(shown);
    };
  }

  // Stand in for the real PC and the real Windows pages, in tests.
  internal Func<PcReport> Source { get; set; } = PcReport.Read;
  internal Action<string> OpenPage { get; set; } = WindowsPages.Open;

  internal Task RefreshAsync() => ReadAsync();

  async Task ReadAsync()
  {
    if (isReading) return;
    isReading = true;
    refreshButton.IsEnabled = false;
    try
    {
      Show(await Task.Run(Source));
      Tell(null);
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or ExternalException or InvalidOperationException)
    {
      if (shown is null) progress.Text = $"This PC could not be read. {error.Message}";
      else Tell($"This PC could not be read. {error.Message}");
    }
    finally
    {
      isReading = false;
      refreshButton.IsEnabled = true;
    }
  }

  void Show(PcReport report)
  {
    shown = report;
    progress.Visibility = Visibility.Collapsed;
    content.Visibility = Visibility.Visible;

    var memory = report.Memory;
    usage.Text = memory is null ? "Memory use could not be read" : $"{Wording.Bytes(memory.InUse)} of memory in use, {Wording.Bytes(memory.Free)} free";
    installed.Text = memory is null ? "" : PcWording.Installed(memory);
    users.ItemsSource = memory is null ? null : MemoryItem.From(memory);
    ShowBar(memory);

    var suggestions = PcWording.Advice(report);
    advice.ItemsSource = suggestions;
    advicePart.Visibility = When(suggestions.Count > 0);
    // A virtual machine lists a hundred and more empty slots that nothing can be put into.
    sticks.ItemsSource = PartItem.From(report.IsVirtual ? report.Sticks.Where(stick => !stick.IsEmpty).ToList() : report.Sticks);
    noSticks.Visibility = When(report.Sticks.Count == 0);
    slots.ItemsSource = PartItem.From(report.Slots);
    noSlots.Visibility = When(report.Slots.Slots.Count == 0);
    var others = PartItem.Elsewhere(report.Slots);
    elsewhere.ItemsSource = others;
    elsewherePart.Visibility = When(others.Count > 0);
  }

  static Visibility When(bool isShown) => isShown ? Visibility.Visible : Visibility.Collapsed;

  void ShowBar(MemoryUse? memory)
  {
    bar.Children.Clear();
    bar.ColumnDefinitions.Clear();
    if (memory is null) return;
    foreach (var kind in new[] { MemoryKind.Program, MemoryKind.Windows, MemoryKind.Shared })
    {
      var segment = new Rectangle { Fill = MemoryItem.BrushOf(kind), Margin = new Thickness(0, 0, 2, 0) };
      Grid.SetColumn(segment, bar.ColumnDefinitions.Count);
      bar.ColumnDefinitions.Add(Part(memory.Entries.Where(entry => entry.Kind == kind).Sum(entry => entry.Size)));
      bar.Children.Add(segment);
    }
    bar.ColumnDefinitions.Add(Part(memory.Free));

    static ColumnDefinition Part(long size) => new() { Width = new GridLength(size, GridUnitType.Star) };
  }

  void Tell(string? text)
  {
    problem.Text = text ?? "";
    problem.Visibility = When(text is not null);
  }

  async void OnRefresh(object sender, RoutedEventArgs click) => await ReadAsync();

  void OnStartupApps(object sender, RoutedEventArgs click) => Open(WindowsPages.StartupApps, "Startup apps");

  void OnTaskManager(object sender, RoutedEventArgs click) => Open(WindowsPages.TaskManager, "Task Manager");

  void Open(string page, string name)
  {
    try
    {
      OpenPage(page);
      Tell(null);
    }
    catch (Win32Exception error) { Tell($"{name} could not be opened. {error.Message}"); }
  }
}
