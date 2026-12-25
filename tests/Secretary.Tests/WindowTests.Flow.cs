using System.Windows;
using System.Windows.Controls;
using Secretary.Interface;

namespace Secretary.Tests;

public partial class WindowTests
{
  static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

  static bool IsShown(MainWindow window, string name) => Part<UIElement>(window, name).Visibility == Visibility.Visible;

  [Fact]
  public Task OpensOnOrganizedAndNextWalksTheSteps() => OnScreen(isPreview: false, async window =>
  {
    var next = Part<Button>(window, "nextButton");
    Assert.True(Part<RadioButton>(window, "organizedTab").IsChecked);
    Assert.True(IsShown(window, "organizedView"));
    Assert.False(IsShown(window, "diskView") || IsShown(window, "driveList"));
    Assert.Equal(("Next: Duplicates", Visibility.Visible, true, true), (next.Content, next.Visibility, next.Focusable, next.IsTabStop));
    await Picture(window, "flow-open-dark");

    Click(next);
    Assert.True(Part<RadioButton>(window, "duplicatesTab").IsChecked);
    Assert.True(IsShown(window, "duplicatesView"));
    Assert.Equal("Next: Filing", next.Content);
    await Until(() => Part<TextBlock>(Part<DuplicatesView>(window, "duplicatesView"), "progressText").Text == "No copies found");
    await Picture(window, "flow-duplicates-dark");

    Click(next);
    Assert.True(Part<RadioButton>(window, "filingTab").IsChecked);
    Assert.True(IsShown(window, "filingView"));
    Assert.False(IsShown(window, "nextButton"));
  });

  [Fact]
  public Task DiskSpaceIsOnePlaceWithBothLists() => OnScreen(isPreview: false, async window =>
  {
    var disk = Part<RadioButton>(window, "diskTab");
    disk.IsChecked = true;
    Assert.True(IsShown(window, "diskView") && IsShown(window, "driveList"));
    Assert.False(IsShown(window, "largestView") || IsShown(window, "nextButton"));

    Part<RadioButton>(window, "largestTab").IsChecked = true;
    Assert.True(disk.IsChecked);
    Assert.True(IsShown(window, "largestView"));
    Assert.False(IsShown(window, "diskView"));

    Part<RadioButton>(window, "pcTab").IsChecked = true;
    Assert.True(IsShown(window, "pcView"));
    Assert.False(IsShown(window, "largestView") || IsShown(window, "driveList") || IsShown(window, "nextButton"));

    // The list last looked at is the one Disk space comes back to.
    disk.IsChecked = true;
    Assert.True(IsShown(window, "largestView"));
    Part<RadioButton>(window, "foldersTab").IsChecked = true;
    Assert.True(IsShown(window, "diskView"));

    // Many drives wrap inside the narrowest window.
    var drives = Part<ItemsControl>(window, "driveList");
    for (char letter = 'M'; letter <= 'T'; letter++)
      drives.Items.Add(new RadioButton { Content = new TextBlock { Text = $"{letter}: 931 GB free" }, GroupName = "Drives", Style = (Style)window.FindResource("Drive") });
    (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
    await Settle();
    var content = (FrameworkElement)window.Content;
    foreach (RadioButton choice in drives.Items)
      Assert.True(choice.TranslatePoint(new Point(choice.ActualWidth, 0), content).X <= content.ActualWidth + 0.5);
    await Picture(window, "flow-disk-narrow-dark");
    Theme.Apply(isDark: false);
    await Picture(window, "flow-disk-narrow-light");
    Part<RadioButton>(window, "organizedTab").IsChecked = true;
    await Picture(window, "flow-open-narrow-light");
    Theme.Apply(isDark: true);
  });

  [Fact]
  public Task OrganizeNowIsTheMainButtonOnlyOnItsOwnStep() => OnScreen(isPreview: true, async window =>
  {
    var organize = Part<Button>(window, "organizeButton");
    Assert.Same(window.FindResource("PrimaryAction"), organize.Style);
    (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
    await Picture(window, "flow-preview-narrow-dark");

    Part<RadioButton>(window, "filingTab").IsChecked = true;
    Assert.Equal(Visibility.Visible, organize.Visibility);
    Assert.Same(window.FindResource("Action"), organize.Style);
    var filing = Part<FilingView>(window, "filingView");
    await Until(() => Part<TextBlock>(filing, "progressText").Text != "Reading your files" || Part<FrameworkElement>(filing, "results").Visibility == Visibility.Visible);
    await Picture(window, "flow-preview-filing-narrow-dark");
  });
}
