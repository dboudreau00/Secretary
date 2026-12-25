using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Secretary.Core;

namespace Secretary.Interface;

// One file on a shelf with the folder, and perhaps the name, suggested for it.
sealed class FilingItem : INotifyPropertyChanged
{
  readonly Places places;
  bool isIncluded;

  public FilingItem(Suggestion suggestion, Places places)
  {
    (Suggestion, this.places) = (suggestion, places);
    isIncluded = suggestion.HasAny;
  }

  public event PropertyChangedEventHandler? PropertyChanged;

  public Suggestion Suggestion { get; }
  public string Path => Suggestion.File.Path;
  public string Name => System.IO.Path.GetFileName(Suggestion.File.Path);
  public string NowIn => places.Shorten(Suggestion.File.Shelf);
  public string Folder => Suggestion.Folder ?? "";
  public string NewName => Suggestion.Name ?? "";
  public string From => Suggestion.HasAny ? Suggestion.Source : "";
  public bool CanInclude => Suggestion.HasAny;
  public string Spoken => !CanInclude ? $"{Name}, in {NowIn}. No suggestion"
    : $"{Name}, in {NowIn}. Folder {Folder}{(NewName.Length > 0 ? ", new name " + NewName : "")}, from {From}. {(IsIncluded ? "Included" : "Left out")}";

  public bool IsIncluded
  {
    get => isIncluded && CanInclude;
    set
    {
      isIncluded = value;
      PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsIncluded)));
    }
  }

  // After an assistant answered. A file that gained its first suggestion is included.
  public void Reread(bool hadSuggestion)
  {
    if (!hadSuggestion) isIncluded = CanInclude;
    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
  }
}

partial class FilingView : UserControl
{
  const double RowHeight = 36;

  Organizer? organizer;
  AssistantClient? client;
  AssistantSettings settings = new();
  List<FilingItem> items = new();
  CancellationTokenSource? asking;
  // The setup is put away until asked for, and files without a suggestion stay out of the list likewise.
  bool isShowingSettings, isSettingUp, showsAll;

  public FilingView() => InitializeComponent();

  public event Action<IReadOnlyList<Suggestion>>? FileRequested;
  public event Action<string>? ShowRequested;

  public bool IsAsking => asking is not null;

  public void Use(Organizer source, AssistantClient assistantClient)
  {
    (organizer, client) = (source, assistantClient);
    try { settings = source.WithAssistant(store => store.Load()); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { settings = new AssistantSettings(); }

    providers.Items.Clear();
    foreach (var info in Providers.All)
    {
      var choice = new RadioButton
      {
        Content = info.Name, GroupName = "Providers", Tag = info.Id, Style = (Style)FindResource("Drive"),
        Margin = new Thickness(providers.Items.Count == 0 ? 0 : 6, 0, 0, 0), Padding = new Thickness(10, 4, 10, 4),
        IsChecked = info.Id == settings.Provider,
      };
      choice.Checked += OnProviderChosen;
      providers.Items.Add(choice);
    }
    ShowSettings();
  }

  public void ShowProgress(string text)
  {
    progressText.Text = text;
    results.Visibility = Visibility.Collapsed;
    progress.Visibility = Visibility.Visible;
    ShowActions();
  }

  public void Show(IReadOnlyList<Suggestion> suggestions, Places places)
  {
    foreach (var item in items) item.PropertyChanged -= OnItemChanged;
    items = suggestions.Select(suggestion => new FilingItem(suggestion, places)).ToList();
    foreach (var item in items) item.PropertyChanged += OnItemChanged;
    ShowRows();
    Say("");
    if (items.Count == 0)
    {
      ShowProgress("Nothing to file");
      return;
    }
    progress.Visibility = Visibility.Collapsed;
    results.Visibility = Visibility.Visible;
    ShowActions();
  }

  void OnItemChanged(object? sender, PropertyChangedEventArgs change) => ShowActions();

  void ShowActions()
  {
    int included = items.Count(item => item.IsIncluded), suggested = items.Count(item => item.CanInclude), others = items.Count - suggested;
    title.Text = suggested == 0 ? "No suggestions" : Wording.Files(suggested);
    moreButton.Content = $"{(showsAll ? "Hide" : "Show")} {others:N0} with no suggestion";
    moreButton.Visibility = others > 0 ? Visibility.Visible : Visibility.Collapsed;
    columns.Visibility = suggested > 0 || showsAll ? Visibility.Visible : Visibility.Collapsed;
    fileButton.Content = $"File {included:N0}";
    fileButton.Visibility = suggested > 0 ? Visibility.Visible : Visibility.Collapsed;
    fileButton.IsEnabled = included > 0 && !IsAsking;
    // Nothing to ask about while the files are still being read.
    askButton.Content = IsAsking ? "Stop" : $"Ask {settings.Info.Name}";
    askButton.Visibility = IsAsking || settings.IsOn && results.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
    askButton.IsEnabled = IsAsking || settings.IsReady;
    ShowAssistant();
  }

  // Which assistant is on and what it would be sent, seen whether or not the setup is open.
  void ShowAssistant()
  {
    string name = settings.Info.Name;
    if (settings.Provider == Provider.Custom && Uri.TryCreate(settings.Address, UriKind.Absolute, out var server)) name += " at " + server.Authority;
    assistantName.Text = name;
    keyState.Text = !settings.IsOn ? "" : !settings.IsReady ? settings.Model.Length == 0 ? "No model" : "No key"
      : settings.SendsText ? "Sends names and the start of each document" : "Sends names only";
    setupButton.Content = isSettingUp ? "Close" : settings.IsOn ? "Change" : "Set up";
    System.Windows.Automation.AutomationProperties.SetName(setupButton, $"{setupButton.Content} assistant settings");
  }

  void ShowRows()
  {
    var selected = rows.SelectedItem;
    rows.ItemsSource = showsAll ? items : items.Where(item => item.CanInclude).ToList();
    rows.SelectedItem = selected;
  }

  void OnShowMore(object sender, RoutedEventArgs click)
  {
    showsAll = !showsAll;
    ShowRows();
    ShowActions();
  }

  void Say(string text, string count = "") => (status.Text, statusCount.Text) = (text, count);

  // Filing

  void OnFile(object sender, RoutedEventArgs click) =>
    FileRequested?.Invoke(items.Where(item => item.IsIncluded).Select(item => item.Suggestion).ToList());

  async void OnAsk(object sender, RoutedEventArgs click)
  {
    if (asking is { } running)
    {
      running.Cancel();
      return;
    }
    Commit();
    if (organizer is null || client is null || !settings.IsReady) return;

    // An installer Windows already lists as installed is settled. Nothing about it needs to leave the PC.
    var asked = items.Where(item => item.Suggestion.Source != Filing.Installed).Select(item => (Item: item, Had: item.CanInclude)).ToList();
    if (asked.Count == 0) return;

    using var stop = asking = new CancellationTokenSource();
    string name = settings.Info.Name;
    setup.IsEnabled = false;
    Say($"Asking {name}", $"0 of {asked.Count:N0}");
    ShowActions();
    try
    {
      string? key = organizer.WithAssistant(store => store.ReadKey(settings.Provider));
      var folders = organizer.FilingFolders();
      var suggestions = asked.Select(pair => pair.Item.Suggestion).ToList();
      await Assistant.AskAsync(client, settings, key, suggestions, folders,
        done => Dispatcher.BeginInvoke(new Action(() => { if (asking == stop) Say($"Asking {name}", $"{done:N0} of {asked.Count:N0}"); })), stop.Token);
      Say("");
    }
    catch (OperationCanceledException) { Say(""); }
    catch (AssistantException problem) { Say(problem.Message); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Say(error.Message); }
    finally
    {
      asking = null;
      setup.IsEnabled = true;
      foreach (var (item, had) in asked) item.Reread(had);
      ShowRows();
      ShowActions();
    }
  }

  // Settings

  void OnSetup(object sender, RoutedEventArgs click)
  {
    Commit();
    isSettingUp = !isSettingUp;
    ShowSettings();
  }

  void ShowSettings()
  {
    isShowingSettings = true;
    bool isCustom = settings.Provider == Provider.Custom;
    setup.Visibility = isSettingUp ? Visibility.Visible : Visibility.Collapsed;
    details.Visibility = settings.IsOn ? Visibility.Visible : Visibility.Collapsed;
    addressPart.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
    model.Text = settings.Model;
    address.Text = settings.Address;
    sendsText.IsChecked = settings.SendsText;
    suggestsNames.IsChecked = settings.SuggestsNames;
    isShowingSettings = false;
    ShowKey();
    ShowActions();
  }

  void ShowKey()
  {
    bool isSaved = settings.HasKey;
    key.Visibility = isSaved ? Visibility.Collapsed : Visibility.Visible;
    savedKey.Visibility = isSaved ? Visibility.Visible : Visibility.Collapsed;
    keyButton.Content = isSaved ? "Forget" : "Save";
    keyButton.IsEnabled = isSaved || key.SecurePassword.Length > 0;
  }

  bool Store(Action<AssistantStore> change)
  {
    if (organizer is null) return false;
    try
    {
      organizer.WithAssistant(store => { change(store); return true; });
      Say("");
      return true;
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
    {
      Say("The settings could not be saved");
      return false;
    }
  }

  void OnProviderChosen(object sender, RoutedEventArgs change)
  {
    if (((RadioButton)sender).Tag is not Provider chosen || chosen == settings.Provider) return;
    settings.Provider = chosen;
    key.Clear();
    Store(store => store.Save(settings));
    ShowSettings();
  }

  // An arrow key chooses the next provider. On its own it would only move the focus along the row.
  void OnProviderKeyDown(object sender, KeyEventArgs press)
  {
    int step = press.Key switch { Key.Left or Key.Up => -1, Key.Right or Key.Down => 1, _ => 0 };
    if (step == 0 || press.OriginalSource is not RadioButton current) return;
    var choices = providers.Items.Cast<RadioButton>().ToList();
    var next = choices[(choices.IndexOf(current) + step + choices.Count) % choices.Count];
    press.Handled = true;
    next.IsChecked = true;
    next.Focus();
  }

  void OnFieldLeft(object sender, RoutedEventArgs change) => Commit();

  void OnFieldKeyDown(object sender, KeyEventArgs press)
  {
    if (press.Key != Key.Enter) return;
    press.Handled = true;
    Commit();
  }

  // Takes over what is typed in the model and address fields. Called when a field is left, on Enter, before
  // an assistant is asked and when the window closes, so a typed name is never lost or passed by.
  public void Commit()
  {
    if (isShowingSettings || !settings.IsOn || model.Text.Trim() == settings.Model && address.Text.Trim() == settings.Address) return;
    (settings.Model, settings.Address) = (model.Text, address.Text.Trim());
    Store(store => store.Save(settings));
    ShowSettings();
  }

  void OnTick(object sender, RoutedEventArgs change)
  {
    if (isShowingSettings) return;
    (settings.SendsText, settings.SuggestsNames) = (sendsText.IsChecked == true, suggestsNames.IsChecked == true);
    Store(store => store.Save(settings));
    ShowActions();
  }

  void OnKeyChanged(object sender, RoutedEventArgs change) => ShowKey();

  void OnKeyKeyDown(object sender, KeyEventArgs press)
  {
    if (press.Key != Key.Enter || key.SecurePassword.Length == 0) return;
    press.Handled = true;
    OnKeyButton(sender, press);
  }

  void OnKeyButton(object sender, RoutedEventArgs click)
  {
    var provider = settings.Provider;
    if (settings.HasKey)
    {
      if (Store(store => store.ForgetKey(provider))) settings.SavedKeys.Remove(provider);
      ShowSettings();
      key.Focus();
      return;
    }
    string typed = key.Password.Trim();
    key.Clear();
    if (typed.Length == 0) return;
    if (!AssistantStore.IsKey(typed)) Say("That is not a key. A key has no spaces in it");
    else if (Store(store => store.SaveKey(provider, typed))) settings.SavedKeys.Add(provider);
    ShowSettings();
  }

  // Rows

  // The list is as tall as whole rows fit, so no row is ever cut through at the bottom.
  void OnListSpaceChanged(object sender, SizeChangedEventArgs change) =>
    rows.Height = Math.Max(RowHeight, Math.Floor(change.NewSize.Height / RowHeight) * RowHeight);

  void OnShow(object sender, RoutedEventArgs click)
  {
    if (rows.SelectedItem is FilingItem item) ShowRequested?.Invoke(item.Path);
  }

  void OnCopyPath(object sender, RoutedEventArgs click)
  {
    if (rows.SelectedItem is FilingItem item) Clipboard.SetDataObject(item.Path, copy: true);
  }

  void OnRowDoubleClick(object sender, MouseButtonEventArgs click)
  {
    if (click.OriginalSource is FrameworkElement { DataContext: FilingItem item } && click.OriginalSource is TextBlock) ShowRequested?.Invoke(item.Path);
  }

  // Heard on the way down: a list takes Space for itself before a row's own handler would see it.
  void OnRowKeyDown(object sender, KeyEventArgs press)
  {
    if (press.OriginalSource is not ListBoxItem || rows.SelectedItem is not FilingItem item) return;
    if (press.Key == Key.Enter) ShowRequested?.Invoke(item.Path);
    else if (press.Key == Key.Space && item.CanInclude) item.IsIncluded = !item.IsIncluded;
    else return;
    press.Handled = true;
  }
}
