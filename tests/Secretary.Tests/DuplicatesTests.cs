using System.IO;
using Secretary.Core;

namespace Secretary.Tests;

public class DuplicatesTests : IDisposable
{
  readonly Sandbox sandbox = new();
  public void Dispose() => sandbox.Dispose();

  static string Content(char letter, int length = 5000) => new(letter, length);

  List<CopySet> Find(HashCache? cache = null, Action<CopyProgress>? progress = null) =>
    Duplicates.Find(sandbox.Places, CancellationToken.None, sandbox.History().MadeFolders(), cache, progress);

  Planner Planner() => new(sandbox.Places, sandbox.History(), Shortcuts.Targets(sandbox.Places.ShortcutFolders));

  CopyState StateOf(CopySet set, string relative) => set.Copies.Single(copy => copy.Path == sandbox.PathOf(relative)).State;

  [Fact]
  public void ACopyInTheUsersOwnFolderAlwaysStays()
  {
    sandbox.Write(@"Documents\Housing\Lease\Lease.pdf", Content('a'));
    sandbox.Write(@"Desktop\Lease.pdf", Content('a'));
    sandbox.Write(@"Documents\PDFs\Lease copy.pdf", Content('a'));

    var set = Assert.Single(Find());
    Assert.Equal(CopyState.InFolder, StateOf(set, @"Documents\Housing\Lease\Lease.pdf"));
    Assert.Equal(CopyState.SetAside, StateOf(set, @"Desktop\Lease.pdf"));
    Assert.Equal(CopyState.SetAside, StateOf(set, @"Documents\PDFs\Lease copy.pdf"));
    Assert.Equal(2, set.Movable);
    Assert.Equal(10000, set.Extra);
  }

  [Fact]
  public void AmongLooseCopiesTheOneOnAShelfStays()
  {
    sandbox.Write(@"Downloads\Firefox Setup.exe", Content('f'));
    sandbox.Write(@"Downloads\Installers\Firefox Setup.exe", Content('f'));

    var set = Assert.Single(Find());
    Assert.Equal(CopyState.Stays, StateOf(set, @"Downloads\Installers\Firefox Setup.exe"));
    Assert.Equal(CopyState.SetAside, StateOf(set, @"Downloads\Firefox Setup.exe"));
  }

  [Fact]
  public void AFolderTheUserMadeInsideAShelfIsTheirOwn()
  {
    sandbox.Write(@"Documents\PDFs\My taxes\Return.pdf", Content('t'));
    sandbox.Write(@"Desktop\Return.pdf", Content('t'));

    var set = Assert.Single(Find());
    Assert.Equal(CopyState.InFolder, StateOf(set, @"Documents\PDFs\My taxes\Return.pdf"));
    Assert.Equal(CopyState.SetAside, StateOf(set, @"Desktop\Return.pdf"));
  }

  [Fact]
  public void AFolderARunMadeIsNotTheUsersOwn()
  {
    string invoice = sandbox.Write(@"Documents\PDFs\Invoice 20418.pdf", Content('i'));
    var history = sandbox.History();
    var row = Assert.Single(Filing.Collect(sandbox.Places, CancellationToken.None));
    Mover.Execute(history.Begin(Filing.Plan(new[] { row }, new Planner(sandbox.Places, history, new HashSet<string>())).Moves), CancellationToken.None);
    Assert.False(File.Exists(invoice));
    sandbox.Write(@"Documents\Housing\Invoice 20418.pdf", Content('i'));

    var set = Assert.Single(Find());
    Assert.Equal(CopyState.InFolder, StateOf(set, @"Documents\Housing\Invoice 20418.pdf"));
    Assert.Equal(CopyState.SetAside, StateOf(set, @"Documents\PDFs\Invoices\Invoice 20418.pdf"));
  }

  [Fact]
  public void TwoNamesOfOneFileAreNotCopies()
  {
    string first = sandbox.Write(@"Desktop\Lease.pdf", Content('a'));
    string second = sandbox.PathOf(@"Downloads\Lease again.pdf");
    Shell.Command($"mklink /H \"{second}\" \"{first}\" >nul");
    Assert.Empty(Find());

    sandbox.Write(@"Documents\Housing\Lease.pdf", Content('a'));
    var set = Assert.Single(Find());
    Assert.Equal(2, set.Copies.Count);
    Assert.Equal(1, set.Movable);
  }

  [Fact]
  public void WhatWasReadOfAFileIsNotReadAgain()
  {
    sandbox.Write(@"Desktop\Film.mov", Content('f', 300_000));
    string copy = sandbox.Write(@"Videos\Film.mov", Content('f', 300_000));
    sandbox.Write(@"Downloads\Other.mov", Content('f', 299_999) + "g");
    var cache = new HashCache();
    var steps = new List<CopyProgress>();

    var first = Assert.Single(Find(cache, steps.Add));
    Assert.Equal(2, first.Copies.Count);
    Assert.Equal((3, 3, 3, 900_000L, 900_000L), (steps.Last().Files, steps.Last().Compared, steps.Last().ToCompare, steps.Last().BytesRead, steps.Last().BytesToRead));

    steps.Clear();
    Assert.Equal(first.Copies, Assert.Single(Find(cache, steps.Add)).Copies);
    Assert.Equal((0L, 0L), (steps.Last().BytesRead, steps.Last().BytesToRead));

    // A file that moved on its drive is still the same file, and one that changed is read again.
    File.Move(copy, sandbox.PathOf(@"Videos\Film (2).mov"));
    File.WriteAllText(sandbox.PathOf(@"Downloads\Other.mov"), Content('f', 300_000));
    steps.Clear();
    Assert.Equal(3, Assert.Single(Find(cache, steps.Add)).Copies.Count);
    Assert.Equal((300_000L, 300_000L), (steps.Last().BytesRead, steps.Last().BytesToRead));
  }

  [Fact]
  public void ASetWithoutTheCopiesThatMoved()
  {
    sandbox.Write(@"Documents\Housing\Lease.pdf", Content('a'));
    sandbox.Write(@"Documents\Archive\Lease.pdf", Content('a'));
    string loose = sandbox.Write(@"Desktop\Lease.pdf", Content('a'));
    var set = Assert.Single(Find());

    var left = set.Without(new[] { loose })!;
    Assert.Equal((2, 0), (left.Copies.Count, left.Movable));
    Assert.Null(left.Without(new[] { sandbox.PathOf(@"Documents\Archive\Lease.pdf") }));
  }

  [Fact]
  public void TwoCopiesInOwnFoldersAreListedButNeverMoved()
  {
    sandbox.Write(@"Documents\Taxes\2025\Return.pdf", Content('t'));
    sandbox.Write(@"Documents\Archive\2025\Return.pdf", Content('t'));

    var set = Assert.Single(Find());
    Assert.Equal(0, set.Movable);
    Assert.Empty(Duplicates.Plan(set, sandbox.Places, Planner()).Moves);
  }

  [Fact]
  public void AmongLooseCopiesTheOneOutsideDesktopAndDownloadsStays()
  {
    sandbox.Write(@"Downloads\Trip.mov", Content('v'));
    sandbox.Write(@"Desktop\Trip.mov", Content('v'));
    sandbox.Write(@"Videos\Trip.mov", Content('v'));

    var set = Assert.Single(Find());
    Assert.Equal(CopyState.Stays, StateOf(set, @"Videos\Trip.mov"));
    Assert.Equal(2, set.Movable);
  }

  [Fact]
  public void SetsWithACopyThatCanMoveComeFirst()
  {
    sandbox.Write(@"Documents\Taxes\2025\Return.pdf", Content('t', 50_000));
    sandbox.Write(@"Documents\Archive\2025\Return.pdf", Content('t', 50_000));
    sandbox.Write(@"Desktop\Small.pdf", Content('s', 2_000));
    sandbox.Write(@"Downloads\Small.pdf", Content('s', 2_000));
    Assert.Equal(new[] { "Small.pdf", "Return.pdf" }, Find().Select(set => set.Name));
  }

  [Fact]
  public void FilesThatOnlyShareASizeAreNotCopies()
  {
    sandbox.Write(@"Desktop\One.pdf", Content('a'));
    sandbox.Write(@"Downloads\Two.pdf", Content('b'));
    sandbox.Write(@"Downloads\Three.pdf", Content('a', 70000) + "x");
    sandbox.Write(@"Desktop\Four.pdf", Content('a', 70000) + "y");
    Assert.Empty(Find());
  }

  [Fact]
  public void ProjectsProgramsSmallFilesAndOtherKindsAreLeftOut()
  {
    sandbox.Write(@"Desktop\Notes.pdf", Content('n'));
    sandbox.Write(@"Documents\Code\app\.git\HEAD");
    sandbox.Write(@"Documents\Code\app\Notes.pdf", Content('n'));
    sandbox.Write(@"Desktop\tiny.txt", "same");
    sandbox.Write(@"Downloads\tiny.txt", "same");
    sandbox.Write(@"Desktop\tool.dll", Content('d'));
    sandbox.Write(@"Downloads\tool.dll", Content('d'));
    Assert.Empty(Find());
  }

  [Fact]
  public void SettingAsideMovesToDownloadsAndCanBeUndone()
  {
    string kept = sandbox.Write(@"Documents\Housing\Lease.pdf", Content('a'));
    string loose = sandbox.Write(@"Desktop\Lease.pdf", Content('a'));
    string second = sandbox.Write(@"Downloads\Lease.pdf", Content('a'));

    var history = sandbox.History();
    var plan = Duplicates.Plan(Assert.Single(Find()), sandbox.Places, new Planner(sandbox.Places, history, new HashSet<string>()));
    var run = history.Begin(plan.Moves);
    Mover.Execute(run, CancellationToken.None);

    Assert.True(File.Exists(kept));
    Assert.False(File.Exists(loose));
    Assert.True(File.Exists(sandbox.PathOf(@"Downloads\Duplicates\Lease.pdf")));
    Assert.True(File.Exists(sandbox.PathOf(@"Downloads\Duplicates\Lease (2).pdf")));
    Assert.Empty(Find());
    Assert.DoesNotContain(ProfileSearch.Run(sandbox.Places, CancellationToken.None), find => find.Path == sandbox.Places.DuplicatesFolder);

    Assert.Empty(Mover.Undo(run, run.Records));
    Assert.True(File.Exists(loose));
    Assert.True(File.Exists(second));
    Assert.False(Directory.Exists(sandbox.Places.DuplicatesFolder));
  }

  [Fact]
  public void NothingIsSetAsideOnceTheKeptCopyChanged()
  {
    string kept = sandbox.Write(@"Documents\Housing\Lease.pdf", Content('a'));
    string loose = sandbox.Write(@"Desktop\Lease.pdf", Content('a'));
    var set = Assert.Single(Find());

    File.WriteAllText(kept, Content('b'));
    var plan = Duplicates.Plan(set, sandbox.Places, Planner());
    Assert.Empty(plan.Moves);
    Assert.Equal(SkipReason.Changed, Assert.Single(plan.Skipped).Reason);
    Assert.True(File.Exists(loose));
  }

  [Fact]
  public void ACopyThatChangedSinceTheSearchStays()
  {
    sandbox.Write(@"Documents\Housing\Lease.pdf", Content('a'));
    string loose = sandbox.Write(@"Desktop\Lease.pdf", Content('a'));
    var set = Assert.Single(Find());

    File.WriteAllText(loose, Content('c', 6000));
    var plan = Duplicates.Plan(set, sandbox.Places, Planner());
    Assert.Empty(plan.Moves);
    Assert.Equal(SkipReason.Changed, Assert.Single(plan.Skipped).Reason);
  }
}
