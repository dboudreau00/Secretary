using System.Diagnostics;
using System.IO;

namespace Secretary.Core;

// Everything Secretary does with the desktop user's own files, done with that user's rights.
sealed class Organizer : IDisposable
{
  readonly DesktopUser? user;
  readonly HashCache hashes = new();
  readonly ReadCache reads = new();

  Organizer(Places places, DesktopUser? user)
  {
    Places = places;
    this.user = user;
    History = As(() => History.Load(places.HistoryFolder));
  }

  public Places Places { get; }
  // Stands in for the list Windows keeps, in tests.
  internal Func<IReadOnlyList<InstalledProgram>> Installed { get; set; } = InstalledPrograms.Read;
  public History History { get; }

  // Null when nobody can be identified at the desktop. Nothing may be moved then.
  public static Organizer? ForDesktopUser() =>
    DesktopUser.Find() is { } user ? new Organizer(Places.Of(user), user) : null;

  internal static Organizer ForFolders(Places places) => new(places, null);

  public Plan PlanLooseFiles(IReadOnlyList<string>? more = null) => As(() => NewPlanner().PlanLooseFiles(more));

  // The files the user ticked, looked at again: one may have changed since, and new names are chosen for these alone.
  public Plan PlanChosen(IReadOnlyList<PlannedMove> chosen) => As(() => NewPlanner().PlanMoves(chosen.Select(move =>
    new WantedMove(move.Source, Path.GetDirectoryName(move.Target)!, Path.GetFileName(move.Source), move.IsInstaller, move.Size, move.LastWrite))));

  // Null when there is nothing to move, so an uneventful run leaves no history file.
  public Run? Execute(Plan plan, CancellationToken cancel) => plan.Moves.Count == 0 ? null : As(() =>
  {
    var run = History.Begin(plan.Moves);
    Mover.Execute(run, cancel);
    return run;
  });

  public IReadOnlyList<MoveRecord> Undo(Run run, IEnumerable<MoveRecord> records) => As(() => Mover.Undo(run, records));

  public List<FolderFind> Search(CancellationToken cancel) => As(() => ProfileSearch.Run(Places, cancel));

  public List<CopySet> FindCopies(Action<CopyProgress>? progress, CancellationToken cancel)
  {
    var made = History.MadeFolders();
    return As(() => Duplicates.Find(Places, cancel, made, hashes, progress));
  }

  public Plan PlanCopies(CopySet set) => As(() => Duplicates.Plan(set, Places, NewPlanner()));

  public Plan PlanCopies(IReadOnlyList<CopySet> sets) => As(() => Duplicates.Plan(sets, Places, NewPlanner()));

  public List<Suggestion> SuggestFiling(CancellationToken cancel) => As(() => Filing.Collect(Places, cancel, Installed(), reads));

  public List<string> FilingFolders() => As(() => Filing.ExistingFolders(Places));

  public Plan PlanFiling(IReadOnlyList<Suggestion> chosen) => As(() => Filing.Plan(chosen, NewPlanner()));

  // The assistant's settings and key belong to the desktop user, like the files do.
  public T WithAssistant<T>(Func<AssistantStore, T> work) => As(() => work(new AssistantStore(Places.SettingsFolder)));

  public void ShowInExplorer(string path)
  {
    string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
    string arguments = $"/select,\"{path}\"";
    if (user is null) Process.Start(explorer, arguments)?.Dispose();
    else user.Start(explorer, arguments);
  }

  Planner NewPlanner() => new(Places, History, Shortcuts.Targets(Places.ShortcutFolders));

  T As<T>(Func<T> work) => user is null ? work() : user.Run(work);

  public void Dispose() => user?.Dispose();
}
