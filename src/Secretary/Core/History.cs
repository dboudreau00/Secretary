using System.Globalization;
using System.IO;
using System.Text;

namespace Secretary.Core;

enum MoveState { Planned, Done, Failed, Undone }

sealed class MoveRecord
{
  public MoveRecord(int number, PlannedMove move) => (Number, Move) = (number, move);

  public int Number { get; }
  public PlannedMove Move { get; }
  public MoveState State { get; internal set; }
  public string? Problem { get; internal set; }
}

// One run, kept as a tab-separated text file. The whole plan is on disk before the first file moves,
// so an interrupted run can still be undone.
sealed class Run
{
  const string Header = "Secretary history 1";

  readonly List<MoveRecord> records = new();
  readonly List<string> createdFolders = new();
  readonly string file;

  Run(string file, DateTime startedUtc) => (this.file, StartedUtc) = (file, startedUtc);

  public DateTime StartedUtc { get; }
  public IReadOnlyList<MoveRecord> Records => records;
  // A copy: a search may read the list while a run is still adding to it.
  public IReadOnlyList<string> CreatedFolders
  {
    get { lock (createdFolders) return createdFolders.ToList(); }
  }
  public int DoneCount => records.Count(record => record.State == MoveState.Done);

  public static Run Create(string folder, IReadOnlyList<PlannedMove> moves)
  {
    Directory.CreateDirectory(folder);
    var started = DateTime.UtcNow;
    string stem = Path.Combine(folder, started.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture)), path = stem + ".txt";
    for (int number = 2; File.Exists(path); number++) path = $"{stem} {number}.txt";

    var run = new Run(path, started);
    var text = new StringBuilder().AppendLine(Header).AppendLine(Line("started", started.ToString("o", CultureInfo.InvariantCulture)));
    foreach (var move in moves)
    {
      run.records.Add(new MoveRecord(run.records.Count, move));
      text.AppendLine(Line("plan", run.records.Count - 1, move.IsInstaller ? "installer" : "document", move.Size, move.LastWrite, move.Source, move.Target));
    }
    using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
    byte[] bytes = Encoding.UTF8.GetBytes(text.ToString());
    stream.Write(bytes, 0, bytes.Length);
    stream.Flush(flushToDisk: true);
    return run;
  }

  // Null for a file that is not a readable history file.
  public static Run? Load(string path)
  {
    string[] lines = File.ReadAllLines(path);
    if (lines.Length < 2 || lines[0] != Header) return null;
    var started = lines[1].Split('\t');
    if (started.Length != 2 || !DateTime.TryParse(started[1], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var startedUtc)) return null;

    var run = new Run(path, startedUtc);
    foreach (string line in lines.Skip(2)) run.Apply(line.Split('\t'));
    foreach (var record in run.records.Where(record => record.State == MoveState.Planned)) run.Settle(record);
    return run;
  }

  void Apply(string[] fields)
  {
    if (fields.Length == 7 && fields[0] == "plan" && long.TryParse(fields[3], out long size) && long.TryParse(fields[4], out long lastWrite))
    {
      records.Add(new MoveRecord(records.Count, new PlannedMove(fields[5], fields[6], size, lastWrite, fields[2] == "installer")));
      return;
    }
    if (fields.Length == 2 && fields[0] == "folder") createdFolders.Add(fields[1]);
    if (fields.Length < 2 || !int.TryParse(fields[1], out int number) || number < 0 || number >= records.Count) return;
    var record = records[number];
    switch (fields[0])
    {
      case "done": record.State = MoveState.Done; break;
      case "undone": record.State = MoveState.Undone; break;
      case "failed": (record.State, record.Problem) = (MoveState.Failed, fields.Length > 2 ? fields[2] : null); break;
    }
  }

  // The app stopped between the plan and its result. The disk knows whether the file moved.
  static bool HasMoved(PlannedMove move) => File.Exists(move.Target) && !File.Exists(move.Source);

  void Settle(MoveRecord record) =>
    (record.State, record.Problem) = HasMoved(record.Move) ? (MoveState.Done, null) : (MoveState.Failed, "Secretary was closed first");

  public void MarkDone(MoveRecord record)
  {
    Append(Line("done", record.Number));
    record.State = MoveState.Done;
  }

  public void MarkFailed(MoveRecord record, string problem)
  {
    Append(Line("failed", record.Number, problem));
    (record.State, record.Problem) = (MoveState.Failed, problem);
  }

  public void MarkUndone(MoveRecord record)
  {
    Append(Line("undone", record.Number));
    (record.State, record.Problem) = (MoveState.Undone, null);
  }

  public void MarkFolder(string folder)
  {
    Append(Line("folder", folder));
    lock (createdFolders) createdFolders.Add(folder);
  }

  void Append(string line) => File.AppendAllText(file, line + Environment.NewLine);

  static string Line(params object[] fields) =>
    string.Join("\t", fields.Select(field => Convert.ToString(field, CultureInfo.InvariantCulture)!.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')));
}

sealed class History
{
  readonly string folder;
  readonly List<Run> runs;

  History(string folder, List<Run> runs) => (this.folder, this.runs) = (folder, runs);

  // Newest first.
  public IReadOnlyList<Run> Runs => runs;

  public static History Load(string folder)
  {
    var runs = new List<Run>();
    if (Directory.Exists(folder))
      foreach (string file in Directory.EnumerateFiles(folder, "*.txt"))
        if (Run.Load(file) is { } run) runs.Add(run);
    return new History(folder, runs.OrderByDescending(run => run.StartedUtc).ToList());
  }

  public Run Begin(IReadOnlyList<PlannedMove> moves)
  {
    var run = Run.Create(folder, moves);
    lock (runs) runs.Insert(0, run);
    return run;
  }

  // Every folder a run made. A copy lying in one of them is not part of anything the user arranged.
  public List<string> MadeFolders()
  {
    lock (runs) return runs.SelectMany(run => run.CreatedFolders).ToList();
  }

  // Undone in Secretary: leave the place alone for good. Moved back by hand: leave that exact file alone.
  public bool WasPutBack(string path, long size, long lastWrite) => runs.SelectMany(run => run.Records).Any(record =>
    string.Equals(record.Move.Source, path, StringComparison.OrdinalIgnoreCase)
    && (record.State == MoveState.Undone
      || record.State == MoveState.Done && record.Move.Size == size && record.Move.LastWrite == lastWrite));
}
