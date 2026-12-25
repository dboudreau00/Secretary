using System.IO;
using Secretary.Core;

namespace Secretary.Tests;

public class MoverTests : IDisposable
{
  readonly Sandbox sandbox = new();
  public void Dispose() => sandbox.Dispose();

  [Fact]
  public void MovedFilesKeepContentAndDates()
  {
    string source = sandbox.Write(@"Desktop\Lease.pdf", "the lease");
    var changed = new DateTime(2019, 3, 4, 5, 6, 7, DateTimeKind.Utc);
    File.SetLastWriteTimeUtc(source, changed);
    File.SetAttributes(source, FileAttributes.ReadOnly);

    var (_, run) = sandbox.Organize();

    string target = sandbox.PathOf(@"Documents\PDFs\Lease.pdf");
    Assert.Equal(1, run.DoneCount);
    Assert.False(File.Exists(source));
    Assert.Equal("the lease", File.ReadAllText(target));
    Assert.Equal(changed, File.GetLastWriteTimeUtc(target));
    Assert.True(File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly));
  }

  [Fact]
  public void NothingIsEverOverwritten()
  {
    sandbox.Write(@"Desktop\Lease.pdf", "mine");
    var history = sandbox.History();
    var run = history.Begin(sandbox.Plan().Moves);
    sandbox.Write(@"Documents\PDFs\Lease.pdf", "arrived after the plan");

    Mover.Execute(run, CancellationToken.None);

    Assert.Equal("A file with that name is already there", Assert.Single(run.Records).Problem);
    Assert.Equal("mine", File.ReadAllText(sandbox.PathOf(@"Desktop\Lease.pdf")));
    Assert.Equal("arrived after the plan", File.ReadAllText(sandbox.PathOf(@"Documents\PDFs\Lease.pdf")));
  }

  [Fact]
  public void UndoRestoresEverythingAndRemovesOnlyItsOwnEmptyFolders()
  {
    sandbox.Write(@"Desktop\a.pdf", "a");
    sandbox.Write(@"Downloads\b.docx", "b");
    sandbox.Write(@"Downloads\c.msi", "c");
    Directory.CreateDirectory(sandbox.PathOf(@"Documents\Word documents"));
    var before = sandbox.Snapshot();

    var (_, run) = sandbox.Organize();
    Assert.Equal(3, run.DoneCount);
    sandbox.Write(@"Downloads\Installers\kept.msi", "added later");
    Assert.Empty(Mover.Undo(run, run.Records));

    before[@"Downloads\Installers\kept.msi"] = "added later";
    Assert.Equal(before, sandbox.Snapshot());
    Assert.False(Directory.Exists(sandbox.PathOf(@"Documents\PDFs")));
    Assert.True(Directory.Exists(sandbox.PathOf(@"Documents\Word documents")));
  }

  [Fact]
  public void UndoDoesNotReplaceANewFileInTheOldPlace()
  {
    sandbox.Write(@"Desktop\a.pdf", "old");
    var (_, run) = sandbox.Organize();
    sandbox.Write(@"Desktop\a.pdf", "new");

    var stuck = Assert.Single(Mover.Undo(run, run.Records));

    Assert.Equal("A file with that name is already there", stuck.Problem);
    Assert.Equal(MoveState.Done, stuck.State);
    Assert.Equal("new", File.ReadAllText(sandbox.PathOf(@"Desktop\a.pdf")));
    Assert.Equal("old", File.ReadAllText(sandbox.PathOf(@"Documents\PDFs\a.pdf")));
  }

  [Fact]
  public void UndoneFilesStayPutOnLaterRunsEvenAfterEdits()
  {
    string path = sandbox.Write(@"Desktop\Draft.docx", "v1");
    var (_, run) = sandbox.Organize();
    Mover.Undo(run, run.Records);
    File.WriteAllText(path, "version two, longer");

    var plan = sandbox.Plan();
    Assert.Empty(plan.Moves);
    Assert.Equal(SkipReason.PutBack, Assert.Single(plan.Skipped).Reason);
  }

  [Fact]
  public void AFileMovedBackByHandStaysButANewOneWithItsNameMoves()
  {
    string path = sandbox.Write(@"Downloads\Invoice.pdf", "first");
    sandbox.Organize();
    File.Move(sandbox.PathOf(@"Documents\PDFs\Invoice.pdf"), path);
    Assert.Equal(SkipReason.PutBack, Assert.Single(sandbox.Plan().Skipped).Reason);

    File.WriteAllText(path, "a different invoice");
    Assert.Single(sandbox.Plan().Moves);
  }

  [Fact]
  public void ASecondRunHasNothingToDo()
  {
    sandbox.Write(@"Desktop\a.pdf");
    sandbox.Write(@"Downloads\setup.exe");
    sandbox.Organize();
    var plan = sandbox.Plan();
    Assert.Empty(plan.Moves);
    Assert.Empty(plan.Skipped);
  }

  [Fact]
  public void AnInterruptedRunCanBeUndone()
  {
    sandbox.Write(@"Desktop\moved.pdf", "moved");
    sandbox.Write(@"Desktop\waiting.pdf", "waiting");
    var run = sandbox.History().Begin(sandbox.Plan().Moves);
    var first = run.Records.Single(record => record.Move.Source.EndsWith("moved.pdf"));
    Directory.CreateDirectory(Path.GetDirectoryName(first.Move.Target)!);
    File.Move(first.Move.Source, first.Move.Target);

    var reloaded = Assert.Single(sandbox.History().Runs);

    Assert.Equal(new[] { MoveState.Done, MoveState.Failed }, reloaded.Records.Select(record => record.State));
    Assert.Empty(Mover.Undo(reloaded, reloaded.Records));
    Assert.True(File.Exists(sandbox.PathOf(@"Desktop\moved.pdf")));
    Assert.True(File.Exists(sandbox.PathOf(@"Desktop\waiting.pdf")));
  }

  [Fact]
  public void HistorySurvivesARestart()
  {
    sandbox.Write(@"Desktop\Zażółć.pdf", "x");
    sandbox.Write(@"Downloads\Setup.exe", "y");
    var (_, run) = sandbox.Organize();
    Mover.Undo(run, run.Records.Take(1));

    var reloaded = Assert.Single(sandbox.History().Runs);
    Assert.Equal(run.Records.Select(record => (record.Move, record.State)), reloaded.Records.Select(record => (record.Move, record.State)));
    Assert.Equal(run.CreatedFolders, reloaded.CreatedFolders);
    Assert.Equal(run.StartedUtc, reloaded.StartedUtc);
  }

  [Fact]
  public void DamagedHistoryIsSkipped()
  {
    sandbox.Write(@"Desktop\a.pdf");
    sandbox.Organize();
    File.WriteAllText(Path.Combine(sandbox.Places.HistoryFolder, "junk.txt"), "hello");
    File.WriteAllText(Path.Combine(sandbox.Places.HistoryFolder, "empty.txt"), "");
    File.WriteAllText(Path.Combine(sandbox.Places.HistoryFolder, "cut.txt"),
      "Secretary history 1\r\nstarted\t2026-01-02T03:04:05.0000000Z\r\nplan\t0\tdocument\t5\r\ndone\t7\r\ndone\t-1\r\ndone\tx\r\n");
    Assert.Equal(2, sandbox.History().Runs.Count);
  }

  [Fact]
  public void CancellingLeavesTheRestInPlace()
  {
    sandbox.Write(@"Desktop\a.pdf");
    var run = sandbox.History().Begin(sandbox.Plan().Moves);
    using var cancel = new CancellationTokenSource();
    cancel.Cancel();
    Mover.Execute(run, cancel.Token);
    Assert.Equal(MoveState.Failed, Assert.Single(run.Records).State);
    Assert.True(File.Exists(sandbox.PathOf(@"Desktop\a.pdf")));
  }

  [Fact]
  public void AFileInTheWayOfAFolderIsReported()
  {
    sandbox.Write(@"Documents\PDFs", "a file with the folder's name");
    sandbox.Write(@"Desktop\a.pdf");
    var (_, run) = sandbox.Organize();
    Assert.Equal("A file named PDFs is in the way", Assert.Single(run.Records).Problem);
  }
}
