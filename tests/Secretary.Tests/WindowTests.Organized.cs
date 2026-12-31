using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Secretary.Interface;

namespace Secretary.Tests;

public partial class WindowTests
{
  [Fact]
  public Task OneFileIsPutBackFromTheSelectedRow() => OnScreen(organizes: true, async window =>
  {
    Part<RadioButton>(window, "organizedTab").IsChecked = true;
    var organized = Part<OrganizedView>(window, "organizedView");
    var rows = Part<ListBox>(organized, "rows");
    await Settle();
    await Picture(window, "moved-dark");

    MoveItem Row() => rows.Items.Cast<MoveItem>().Single(row => row.Name == "Ideas.txt");
    ListBoxItem Container() => (ListBoxItem)rows.ItemContainerGenerator.ContainerFromItem(Row());
    Button UndoIn(ListBoxItem item) => Inside<Button>(item).Single();
    Assert.All(Inside<Button>(rows), button => Assert.NotEqual(Visibility.Visible, button.Visibility));
    Assert.Equal("Desktop  \u2192  Documents\\Text files", Row().Route);

    rows.SelectedItem = Row();
    await Settle();
    Assert.Equal(Visibility.Visible, UndoIn(Container()).Visibility);
    await Picture(window, "selected-dark");

    // Tab goes from the row to its Undo button.
    Container().Focus();
    Container().MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    Assert.Same(UndoIn(Container()), Keyboard.FocusedElement);

    // And Ctrl+Z, which is the Undo command, does the same from the row itself.
    Assert.Contains(ApplicationCommands.Undo.InputGestures.OfType<KeyGesture>(), gesture => gesture.Key == Key.Z && gesture.Modifiers == ModifierKeys.Control);
    ApplicationCommands.Undo.Execute(null, Container());
    await Until(() => Part<TextBlock>(window, "outcome").Text == "Put back 1 file");

    Assert.True(File.Exists(sandbox.PathOf(@"Desktop\Ideas.txt")));
    Assert.Equal(("Desktop", "Put back", false), (Row().Route, Row().State, Row().CanUndo));
    Assert.Equal("Ideas.txt, in Desktop. Put back", Row().Spoken);
    await Picture(window, "one-back-dark");

    Part<Button>(organized, "sectionAction").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    await Until(() => Part<TextBlock>(window, "outcome").Text == "Put back 8 files");
    Assert.Equal("Put back", Part<ListBox>(organized, "sections").Items.Cast<SectionItem>().First().CountText);
    Assert.Equal(Visibility.Collapsed, Part<Button>(organized, "sectionAction").Visibility);
    await Picture(window, "all-back-dark");

    (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
    Theme.Apply(isDark: false);
    await Picture(window, "narrow-light");
    organized.Select(OrganizedView.InFolders);
    await Picture(window, "narrow-folders-light");
    Theme.Apply(isDark: true);
  });

  [Fact]
  public Task AFileThatCannotBePutBackSaysWhyAndKeepsItsUndo() => OnScreen(organizes: true, async window =>
  {
    Part<RadioButton>(window, "organizedTab").IsChecked = true;
    var organized = Part<OrganizedView>(window, "organizedView");
    var rows = Part<ListBox>(organized, "rows");
    MoveItem Row() => rows.Items.Cast<MoveItem>().Single(row => row.Name == "Ideas.txt");
    using (new FileStream(sandbox.PathOf(@"Documents\Text files\Ideas.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
    {
      await Settle();
      ApplicationCommands.Undo.Execute(null, rows);
      Assert.Equal("Organized 7 documents and 2 installers", Part<TextBlock>(window, "outcome").Text);
      rows.SelectedItem = Row();
      ApplicationCommands.Undo.Execute(null, rows);
      await Until(() => Part<TextBlock>(window, "outcome").Text == "Put back 0 of 1 file");
    }

    Assert.True(Row().CanUndo);
    Assert.NotEqual("", Row().State);
    Assert.EndsWith(@"Documents\Text files", Row().Route);
    rows.SelectedItem = Row();
    (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
    await Picture(window, "stuck-narrow-dark");
  });

  [Fact]
  public Task APreviewListsWhereFilesWouldGoAndOffersNoUndo() => OnScreen(organizes: false, async window =>
  {
    Part<RadioButton>(window, "organizedTab").IsChecked = true;
    var organized = Part<OrganizedView>(window, "organizedView");
    var rows = Part<ListBox>(organized, "rows");
    await Settle();

    var planned = rows.Items.Cast<MoveItem>().ToList();
    Assert.Equal(planned.Select(row => row.To).OrderBy(to => to, StringComparer.CurrentCultureIgnoreCase), planned.Select(row => row.To));
    Assert.All(planned, row => Assert.False(row.CanUndo));
    Assert.Equal("Untick all", Part<Button>(organized, "sectionAction").Content);
    rows.SelectedIndex = 0;
    await Settle();
    Assert.All(Inside<Button>(rows), button => Assert.NotEqual(Visibility.Visible, button.Visibility));
    Theme.Apply(isDark: false);
    await Picture(window, "preview-organized-light");
    organized.Select(OrganizedView.Stayed);
    await Picture(window, "preview-stayed-light");
    organized.Select(OrganizedView.InFolders);
    await Picture(window, "preview-folders-light");
    Theme.Apply(isDark: true);
  });

  [Fact]
  public Task WithNothingToShowOneLineSaysSo() => OnScreen(organizes: true, async window =>
  {
    Part<RadioButton>(window, "organizedTab").IsChecked = true;
    var organized = Part<OrganizedView>(window, "organizedView");
    await Settle();

    Assert.Empty(Part<ListBox>(organized, "sections").Items);
    Assert.Equal(Visibility.Collapsed, Part<ListBox>(organized, "sections").Visibility);
    Assert.Equal("Nothing to organize", Part<TextBlock>(organized, "empty").Text);
    Assert.Equal(Visibility.Collapsed, Part<Button>(organized, "sectionAction").Visibility);
    await Picture(window, "nothing-dark");
  }, before: () =>
  {
    foreach (string file in Directory.GetFiles(sandbox.Places.Profile, "*", SearchOption.AllDirectories)) File.Delete(file);
  });
}
