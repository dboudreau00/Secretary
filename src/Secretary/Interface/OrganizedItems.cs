using Secretary.Core;

namespace Secretary.Interface;

// An entry in the left-hand list: a run, the files that stayed, or the folders that hold more.
sealed class SectionItem
{
  public SectionItem(string title, int count, IReadOnlyList<object> rows, Run? run = null) => (Title, Count, Rows, Run) = (title, count, rows, run);

  public string Title { get; }
  public int Count { get; }
  public IReadOnlyList<object> Rows { get; }
  public Run? Run { get; }
  public string CountText => Count.ToString("N0");
  public string Spoken => $"{Title}, {CountText}";
}

sealed class MoveItem
{
  readonly Places places;
  public MoveItem(Run? run, MoveRecord record, Places places) => (Run, Record, this.places) = (run, record, places);

  public Run? Run { get; }
  public MoveRecord Record { get; }
  public string Name => System.IO.Path.GetFileName(Record.Move.Target);
  public string From => Folder(Record.Move.Source);
  public string To => Folder(Record.Move.Target);
  public string SizeText => Wording.Bytes(Record.Move.Size);
  public string CurrentPath => Record.State == MoveState.Done ? Record.Move.Target : Record.Move.Source;
  public bool CanUndo => Run is not null && Record.State == MoveState.Done;
  public string State => Record.State == MoveState.Undone ? "Put back" : Record.Problem ?? "";
  public string Spoken => $"{Name}, from {From} to {To}. {State}";

  string Folder(string path) => places.Shorten(System.IO.Path.GetDirectoryName(path)!);
}

sealed class SkippedItem
{
  public SkippedItem(SkippedFile file, Places places)
  {
    CurrentPath = file.Path;
    Name = System.IO.Path.GetFileName(file.Path);
    Folder = places.Shorten(System.IO.Path.GetDirectoryName(file.Path)!);
    Reason = SkipReasons.Text(file.Reason);
  }

  public string CurrentPath { get; }
  public string Name { get; }
  public string Folder { get; }
  public string Reason { get; }
  public string Spoken => $"{Name}, in {Folder}. {Reason}";
}

sealed class FindItem
{
  public FindItem(FolderFind find, Places places) => (Find, Folder) = (find, places.Shorten(find.Path));

  public FolderFind Find { get; }
  public string Folder { get; }
  public string CurrentPath => Find.Path;
  public string Contents => Wording.DocumentsAndInstallers(Find.Documents, Find.Installers);
  public string SizeText => Wording.Bytes(Find.Size);
  public string Spoken => $"{Folder}, {Contents}, {SizeText}";
}
