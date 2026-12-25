using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace Secretary.Core;

enum CopyState { Stays, SetAside, InFolder }

sealed record FileCopy(string Path, long LastWrite, CopyState State);

// One file that exists more than once. Copies that stay come first.
sealed record CopySet(string Name, long Size, FileKind Kind, IReadOnlyList<FileCopy> Copies)
{
  public long Extra => Size * (Copies.Count - 1);
  public int Movable => Copies.Count(copy => copy.State == CopyState.SetAside);

  // The set once some copies have moved away. Null when a single copy is left.
  public CopySet? Without(ICollection<string> moved)
  {
    var left = Copies.Where(copy => !moved.Contains(copy.Path)).ToList();
    return left.Count < 2 ? null : this with { Copies = left };
  }
}

// How far a search is: first files are listed, then files of one size are compared, then large ones are read whole.
sealed record CopyProgress(int Files, int Compared, int ToCompare, long BytesRead, long BytesToRead);

// What was read of a file, kept while it stays the same file. A search after a move then reads nothing twice.
sealed class HashCache
{
  readonly Dictionary<(string File, long Size, long LastWrite, bool IsWhole), string> known = new();

  public string? Find(string file, long size, long lastWrite, bool isWhole)
  {
    lock (known) return known.TryGetValue((file, size, lastWrite, isWhole), out string? hash) ? hash : null;
  }

  public void Keep(string file, long size, long lastWrite, bool isWhole, string hash)
  {
    lock (known) known[(file, size, lastWrite, isWhole)] = hash;
  }
}

// Finds files with the same content in the profile. A copy may be set aside only when it lies loose, directly in
// one of Secretary's folders, or in a folder an earlier run made. A copy in any other folder is the user's own
// arrangement and always stays, so no folder they put together loses a file.
static class Duplicates
{
  const long Smallest = 1024;
  const int HeadLength = 64 * 1024;

  static readonly TimeSpan ReportEvery = TimeSpan.FromMilliseconds(150);

  static readonly HashSet<FileKind> Kinds = new()
  {
    FileKind.Documents, FileKind.Installers, FileKind.Pictures, FileKind.Media, FileKind.Archives, FileKind.DiskImages,
  };

  // In passing: lying on the Desktop or in Downloads, where files arrive and are not meant to stay.
  sealed record Found(string Path, long Size, long LastWrite, string Identity, bool IsLoose, bool IsOwn, bool IsInPassing)
  {
    public bool CanMove => IsLoose || IsOwn;
  }

  public static List<CopySet> Find(Places places, CancellationToken cancel, IEnumerable<string>? madeFolders = null, HashCache? cache = null,
    Action<CopyProgress>? progress = null)
  {
    var hashes = cache ?? new HashCache();
    var clock = Stopwatch.StartNew();
    var reported = TimeSpan.Zero;
    int files = 0, compared = 0, toCompare = 0;
    long bytesRead = 0, bytesToRead = 0;

    void Report(bool isDue = false)
    {
      if (progress is null || !isDue && clock.Elapsed - reported < ReportEvery) return;
      reported = clock.Elapsed;
      progress(new CopyProgress(files, compared, toCompare, bytesRead, bytesToRead));
    }

    var bySize = new Dictionary<long, List<Found>>();
    foreach (var file in Walk(places, madeFolders, cancel))
    {
      if (!bySize.TryGetValue(file.Size, out var same)) bySize[file.Size] = same = new List<Found>();
      same.Add(file);
      files++;
      Report();
    }

    // Two names of one file are not two copies. The name in the user's own folder speaks for the file.
    var candidates = bySize.Values.Where(group => group.Count > 1)
      .Select(group => group.GroupBy(file => file.Identity).Select(names => names.OrderBy(file => file.CanMove).First()).ToList())
      .Where(group => group.Count > 1).ToList();
    toCompare = candidates.Sum(group => group.Count);
    Report(isDue: true);

    // Null for a file that cannot be read now. It is then in no set.
    string? Read(Found file, bool isWhole)
    {
      if (hashes.Find(file.Identity, file.Size, file.LastWrite, isWhole) is { } known) return known;
      string? hash = Hash(file.Path, isWhole ? long.MaxValue : HeadLength, cancel, read =>
      {
        if (!isWhole) return;
        bytesRead += read;
        Report();
      });
      if (hash is not null) hashes.Keep(file.Identity, file.Size, file.LastWrite, isWhole, hash);
      return hash;
    }

    List<List<Found>> Alike(List<Found> group, bool isWhole)
    {
      var byHash = new Dictionary<string, List<Found>>();
      foreach (var file in group)
      {
        if (cancel.IsCancellationRequested) break;
        string? hash = Read(file, isWhole);
        if (!isWhole)
        {
          compared++;
          Report();
        }
        if (hash is null) continue;
        if (!byHash.TryGetValue(hash, out var same)) byHash[hash] = same = new List<Found>();
        same.Add(file);
      }
      return byHash.Values.Where(same => same.Count > 1).ToList();
    }

    var identical = new List<List<Found>>();
    var large = new List<List<Found>>();
    foreach (var group in candidates)
      foreach (var same in Alike(group, isWhole: false))
        (same[0].Size <= HeadLength ? identical : large).Add(same);

    bytesToRead = large.Sum(group => group.Where(file => hashes.Find(file.Identity, file.Size, file.LastWrite, true) is null).Sum(file => file.Size));
    Report(isDue: true);
    foreach (var group in large) identical.AddRange(Alike(group, isWhole: true));
    Report(isDue: true);

    return cancel.IsCancellationRequested ? new List<CopySet>()
      // The sets something can be done about come first, each group with the most space first.
      : identical.Select(Describe).OrderByDescending(set => set.Movable > 0).ThenByDescending(set => set.Extra)
        .ThenBy(set => set.Name, StringComparer.OrdinalIgnoreCase).ToList();
  }

  // The same rules as the search for folders: projects, programs and virtual machines are passed over.
  static IEnumerable<Found> Walk(Places places, IEnumerable<string>? madeFolders, CancellationToken cancel)
  {
    var landing = new HashSet<string>(places.LandingFolders(), StringComparer.OrdinalIgnoreCase);
    var own = new HashSet<string>(Shelves.AllFolders(places).Concat(madeFolders ?? Enumerable.Empty<string>()), StringComparer.OrdinalIgnoreCase);
    var pending = new Stack<string>(landing);
    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    using var cursor = new DirectoryCursor();

    while (pending.Count > 0 && !cancel.IsCancellationRequested)
    {
      string folder = pending.Pop();
      if (!seen.Add(folder) || !cursor.Open(folder)) continue;
      bool isLoose = landing.Contains(folder), isOwn = own.Contains(folder);
      bool isInPassing = IsSame(folder, places.Desktop) || IsSame(folder, places.Downloads);
      string drive = Path.GetPathRoot(folder)?.ToUpperInvariant() ?? "";

      var names = new List<string>();
      var folders = new List<string>();
      var files = new List<Found>();
      while (cursor.MoveNext())
      {
        string name = cursor.Name;
        if (!PathText.IsOrdinary(name)) continue;
        names.Add(name);
        if (cursor.IsLink || (cursor.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || name[0] is '.' or '~') continue;
        if (cursor.IsFolder)
        {
          if (!ProfileSearch.PassedOver.Contains(name)) folders.Add(Path.Combine(folder, name));
        }
        else if ((cursor.Attributes & Planner.CloudOnly) == 0 && cursor.Length >= Smallest && Kinds.Contains(FileKinds.Of(name)))
        {
          string path = Path.Combine(folder, name);
          // A file keeps its number when it is renamed or moved on its drive, so what was read of it stays known.
          string identity = cursor.FileId != 0 ? drive + cursor.FileId.ToString("X") : path.ToUpperInvariant();
          files.Add(new Found(path, cursor.Length, cursor.LastWrite, identity, isLoose, isOwn, isInPassing));
        }
      }

      if (isLoose ? names.Contains(".git") : !isOwn && ProfileSearch.BelongsTogether(names)) continue;
      foreach (string child in folders)
        if (!IsSame(child, places.DuplicatesFolder)) pending.Push(child);
      foreach (var file in files) yield return file;
    }
  }

  static bool IsSame(string folder, string other) => string.Equals(folder.TrimEnd('\\'), other.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

  static string? Hash(string path, long length, CancellationToken cancel, Action<int> onRead)
  {
    try
    {
      using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
      using var sha = SHA256.Create();
      var buffer = new byte[1 << 20];
      long left = length;
      int read;
      while (left > 0 && (read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, left))) > 0)
      {
        if (cancel.IsCancellationRequested) return null;
        sha.TransformBlock(buffer, 0, read, null, 0);
        left -= read;
        onRead(read);
      }
      sha.TransformFinalBlock(buffer, 0, 0);
      return Convert.ToBase64String(sha.Hash);
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
  }

  // When no copy is in a folder of the user's own, one copy stays: the one in a Secretary folder, or else one
  // that is not on the Desktop or in Downloads, or else the oldest.
  static CopySet Describe(List<Found> files)
  {
    bool hasUsersOwn = files.Any(file => !file.CanMove);
    var kept = hasUsersOwn ? null
      : files.OrderByDescending(file => file.IsOwn).ThenBy(file => file.IsInPassing).ThenBy(file => file.LastWrite)
        .ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase).First();
    var copies = files.Select(file => new FileCopy(file.Path, file.LastWrite,
        file == kept ? CopyState.Stays : file.CanMove ? CopyState.SetAside : CopyState.InFolder))
      .OrderBy(copy => copy.State == CopyState.SetAside).ThenBy(copy => copy.Path, StringComparer.OrdinalIgnoreCase).ToList();
    string name = Path.GetFileName(copies[0].Path);
    return new CopySet(name, files[0].Size, FileKinds.Of(name), copies);
  }

  // Nothing is set aside unless a copy that stays is still there, unchanged.
  public static Plan Plan(CopySet set, Places places, Planner planner) => Plan(new[] { set }, places, planner);

  // One planner for all the sets, so two files of one name are never given the same new path.
  public static Plan Plan(IReadOnlyList<CopySet> sets, Places places, Planner planner)
  {
    var wanted = new List<WantedMove>();
    var changed = new List<SkippedFile>();
    foreach (var set in sets)
    {
      var moving = set.Copies.Where(copy => copy.State == CopyState.SetAside)
        .Select(copy => new WantedMove(copy.Path, places.DuplicatesFolder, Path.GetFileName(copy.Path), set.Kind == FileKind.Installers, set.Size, copy.LastWrite));
      // Nothing of a set moves unless a copy that stays is still there as it was found.
      if (set.Copies.Any(copy => copy.State != CopyState.SetAside && IsUnchanged(copy, set.Size))) wanted.AddRange(moving);
      else changed.AddRange(moving.Select(move => new SkippedFile(move.Source, SkipReason.Changed)));
    }
    var plan = planner.PlanMoves(wanted);
    plan.Skipped.AddRange(changed);
    return plan;
  }

  static bool IsUnchanged(FileCopy copy, long size)
  {
    try
    {
      var file = new FileInfo(copy.Path);
      return file.Exists && file.Length == size && file.LastWriteTimeUtc.ToFileTimeUtc() == copy.LastWrite;
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
  }
}
