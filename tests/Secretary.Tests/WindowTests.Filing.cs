using System.IO;
using System.Windows;
using System.Windows.Controls;
using Secretary.Core;
using Secretary.Interface;

namespace Secretary.Tests;

public partial class WindowTests
{
  static void Click(FrameworkElement owner, string name) => Part<Button>(owner, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

  [Fact]
  public Task FilingShowsSuggestionsAndKeepsTheAssistantPutAway() => OnScreen(isPreview: false, async window =>
  {
    Part<RadioButton>(window, "filingTab").IsChecked = true;
    var filing = Part<FilingView>(window, "filingView");
    var rows = Part<ListBox>(filing, "rows");
    await Until(() => rows.Items.Count > 0);

    Assert.All(rows.Items.Cast<FilingItem>(), row => Assert.True(row.CanInclude));
    Assert.Equal("Show 4 with no suggestion", Part<Button>(filing, "moreButton").Content);
    var setup = Part<StackPanel>(filing, "setup");
    var button = Part<Button>(filing, "setupButton");
    Assert.Equal((Visibility.Collapsed, "Set up", "Off"), (setup.Visibility, button.Content, Part<TextBlock>(filing, "assistantName").Text));
    Assert.Equal(Visibility.Collapsed, Part<Button>(filing, "askButton").Visibility);
    await Picture(window, "filing-closed-off-dark");

    Click(filing, "setupButton");
    Assert.Equal((Visibility.Visible, "Close"), (setup.Visibility, button.Content));
    var choices = Part<ItemsControl>(filing, "providers").Items.Cast<RadioButton>().ToList();
    choices[1].IsChecked = true;
    Part<PasswordBox>(filing, "key").Password = "test-key-0123456789";
    Click(filing, "keyButton");
    await Picture(window, "filing-setup-dark");

    // What would be sent is said with the setup put away again, and follows the tick.
    Click(filing, "setupButton");
    var sends = Part<TextBlock>(filing, "keyState");
    Assert.Equal((Visibility.Collapsed, "Change", "Sends names only"), (setup.Visibility, button.Content, sends.Text));
    Assert.Equal(Visibility.Visible, Part<Button>(filing, "askButton").Visibility);
    Part<CheckBox>(filing, "sendsText").IsChecked = true;
    Assert.Equal("Sends names and the start of each document", sends.Text);
    await Picture(window, "filing-closed-on-dark");
    Theme.Apply(isDark: false);
    await Picture(window, "filing-closed-on-light");

    (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
    await Settle();
    var ask = Part<Button>(filing, "askButton");
    Assert.True(sends.TranslatePoint(new Point(sends.ActualWidth, 0), filing).X <= ask.TranslatePoint(new Point(), filing).X, "What is sent runs under the Ask button.");
    await Picture(window, "filing-closed-narrow-light");
    choices[5].IsChecked = true;
    Click(filing, "setupButton");
    await Picture(window, "filing-setup-narrow-light");
    Theme.Apply(isDark: true);
    Assert.Equal("Custom at localhost:11434", Part<TextBlock>(filing, "assistantName").Text);
    Assert.Empty(provider.Requests);
  });

  [Fact]
  public Task WithNoSuggestionsThereIsNothingToFileAndTheFilesCanStillBeShown() => OnScreen(isPreview: false, async window =>
  {
    Part<RadioButton>(window, "filingTab").IsChecked = true;
    var filing = Part<FilingView>(window, "filingView");
    var rows = Part<ListBox>(filing, "rows");
    var title = Part<TextBlock>(filing, "title");
    await Until(() => title.Text == "No suggestions");

    Assert.Empty(rows.Items);
    Assert.Equal(Visibility.Collapsed, Part<Button>(filing, "fileButton").Visibility);
    await Picture(window, "filing-no-suggestions-dark");
    Click(filing, "moreButton");
    Assert.NotEmpty(rows.Items);
  }, before: () =>
  {
    foreach (string file in Directory.GetFiles(sandbox.Places.Profile, "*", SearchOption.AllDirectories)) File.Delete(file);
    sandbox.Write(@"Desktop\Ideas.txt", "ideas");
  });
}
