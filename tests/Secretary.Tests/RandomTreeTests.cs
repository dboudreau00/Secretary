using System.IO;
using Secretary.Core;

namespace Secretary.Tests;

public abstract class RandomTreeTests : IDisposable
{
  readonly Sandbox sandbox = new();
  public void Dispose() => sandbox.Dispose();

  // Many random files: nothing may be lost, changed or duplicated, and undo must give back the same tree.
  protected void NothingIsLostAndUndoIsExact(int seed)
  {
    var random = new Random(seed);
    string[] folders = { "", "Desktop", "Downloads", "Documents", "Pictures", @"Documents\PDFs", @"Documents\Work", @"Downloads\Installers", "OneDrive" };
    string[] names = { "report", "Report", "scan 1", "setup", "Änderung", "a.b.c", "notes (2)", "notes" };
    string[] extensions = { ".pdf", ".docx", ".xlsx", ".txt", ".msi", ".exe", ".jpg", ".zip", ".PDF", "" };
    for (int file = 0; file < 200; file++)
      sandbox.Write(Path.Combine(folders[random.Next(folders.Length)], names[random.Next(names.Length)] + extensions[random.Next(extensions.Length)]),
        $"{seed}-{file}");
    var before = sandbox.Snapshot();

    var (_, run) = sandbox.Organize();
    var after = sandbox.Snapshot();

    Assert.True(run.DoneCount > 20);
    Assert.DoesNotContain(run.Records, record => record.State != MoveState.Done);
    Assert.Equal(before.Values.OrderBy(content => content), after.Values.OrderBy(content => content));
    Assert.Empty(Mover.Undo(run, run.Records));
    Assert.Equal(before, sandbox.Snapshot());
  }
}

// One class per seed, so they run side by side.
public class FirstRandomTree : RandomTreeTests { [Fact] public void Holds() => NothingIsLostAndUndoIsExact(1); }
public class SecondRandomTree : RandomTreeTests { [Fact] public void Holds() => NothingIsLostAndUndoIsExact(2); }
public class ThirdRandomTree : RandomTreeTests { [Fact] public void Holds() => NothingIsLostAndUndoIsExact(3); }
