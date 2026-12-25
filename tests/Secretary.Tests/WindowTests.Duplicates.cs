using System.IO;
using System.Windows;
using System.Windows.Controls;
using Secretary.Core;
using Secretary.Interface;

namespace Secretary.Tests;

public partial class WindowTests
{
  [Fact]
  public Task EveryMovableCopyIsSetAsideInOneRunThatOneUndoPutsBack() => OnScreen(isPreview: false, async window =>
  {
    // Written after the start, so they lie where they are written. Two files share a name but not their content.
    void Twice(string first, string second, char fill, int length)
    {
      sandbox.Write(first, new string(fill, length));
      sandbox.Write(second, new string(fill, length));
    }
    Twice(@"Documents\Trips\Scan.pdf", @"Desktop\Scan.pdf", 'a', 5_000);
    Twice(@"Documents\Work\Scan.pdf", @"Downloads\Scan.pdf", 'b', 6_000);
    Twice(@"Documents\Work\Plan.pdf", @"Documents\Trips\Plan.pdf", 'p', 7_000);
    sandbox.Write(@"Documents\Housing\Lease\Lease agreement 2026.pdf", new string('L', 90_000));
    var before = sandbox.Snapshot();

    Part<RadioButton>(window, "duplicatesTab").IsChecked = true;
    var duplicates = Part<DuplicatesView>(window, "duplicatesView");
    var title = Part<TextBlock>(duplicates, "title");
    var all = Part<Button>(duplicates, "allButton");
    await Until(() => title.Text == "4 files have copies");
    Assert.Equal("Set aside 3 copies", all.Content);
    await Picture(window, "duplicates-all-dark");
    Theme.Apply(isDark: false);
    await Picture(window, "duplicates-all-light");
    Theme.Apply(isDark: true);

    all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await Until(() => title.Text == "1 file has copies");
    Assert.Equal("Set aside 3 copies", Part<TextBlock>(window, "outcome").Text);
    Assert.Equal(Visibility.Collapsed, all.Visibility);
    await Picture(window, "duplicates-nothing-to-move-dark");

    // Copies in the user's own folders stay.
    foreach (string stays in new[] { @"Documents\Trips\Scan.pdf", @"Documents\Work\Scan.pdf", @"Documents\Work\Plan.pdf", @"Documents\Trips\Plan.pdf", @"Documents\Housing\Lease\Lease agreement 2026.pdf" })
      Assert.True(File.Exists(sandbox.PathOf(stays)), stays);
    var moved = Directory.GetFiles(sandbox.Places.DuplicatesFolder).Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal);
    Assert.Equal(new[] { "Lease agreement 2026.pdf", "Scan (2).pdf", "Scan.pdf" }, moved);
    Assert.Equal(2, sandbox.History().Runs.Count);
    Assert.Equal(3, sandbox.History().Runs[0].DoneCount);

    Part<Button>(window, "undoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await Until(() => title.Text == "4 files have copies");
    Assert.Equal(before, sandbox.Snapshot());
  });
}
