using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Secretary.Core;

// A file lying directly in one of Secretary's own folders, with what could be read of it on this PC.
sealed record FilingFile(string Path, string Shelf, bool IsInstaller, long Size, long LastWrite, string? Text, string? Details);

sealed class Suggestion
{
  public Suggestion(FilingFile file) => File = file;

  public FilingFile File { get; }
  public string? Folder { get; set; }
  public string? Name { get; set; }
  public string Source { get; set; } = "";
  public bool HasAny => Folder is not null || Name is not null;
}

// What was read of a file, kept while it stays the same, so the list comes back at once after files moved.
sealed class ReadCache
{
  readonly Dictionary<(string Path, long Size, long LastWrite), (string? Text, InstallerDetails? Details)> known = new();

  public (string? Text, InstallerDetails? Details) Read(string path, long size, long lastWrite, bool isInstaller)
  {
    var key = (path.ToUpperInvariant(), size, lastWrite);
    lock (known)
      if (known.TryGetValue(key, out var kept)) return kept;
    (string? Text, InstallerDetails? Details) read = isInstaller ? (null, InstallerDetails.Read(path)) : (DocumentText.Read(path), null);
    lock (known) known[key] = read;
    return read;
  }
}

// Sorts the files on the shelves into folders: documents by topic, installers by publisher, and installers of
// programs that are already on the PC into one folder of their own.
static class Filing
{
  public const string Rules = "Rules", Installed = "Installed", InstalledFolder = "Already installed";

  public static List<Suggestion> Collect(Places places, CancellationToken cancel, IReadOnlyList<InstalledProgram>? installed = null, ReadCache? cache = null)
  {
    var reads = cache ?? new ReadCache();
    var rows = new List<Suggestion>();
    using var cursor = new DirectoryCursor();
    foreach (string shelf in Shelves.AllFolders(places))
    {
      bool isInstaller = string.Equals(shelf, places.InstallersFolder, StringComparison.OrdinalIgnoreCase);
      if (!cursor.Open(shelf)) continue;
      var found = new List<(string Name, long Size, long LastWrite)>();
      while (cursor.MoveNext())
      {
        string name = cursor.Name;
        bool isPlain = !cursor.IsFolder && !cursor.IsLink && cursor.Length > 0 && PathText.IsOrdinary(name) && name[0] is not ('.' or '~')
          && (cursor.Attributes & (FileAttributes.Hidden | FileAttributes.System | Planner.CloudOnly)) == 0;
        if (isPlain) found.Add((name, cursor.Length, cursor.LastWrite));
      }

      foreach (var (name, size, lastWrite) in found.OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase))
      {
        if (cancel.IsCancellationRequested) return rows;
        string path = Path.Combine(shelf, name);
        var (text, details) = reads.Read(path, size, lastWrite, isInstaller);
        var file = new FilingFile(path, shelf, isInstaller, size, lastWrite, text, details?.Summary);
        bool isInstalled = details is not null && installed is not null && InstalledPrograms.Covers(installed, details);
        string? folder = isInstalled ? InstalledFolder : isInstaller ? FilingRules.Publisher(details?.Company) : FilingRules.Topic(name, text);
        rows.Add(new Suggestion(file) { Folder = folder, Source = isInstalled ? Installed : folder is null ? "" : Rules });
      }
    }
    return rows;
  }

  // The folders already made inside the shelves, so the same topic keeps one name.
  public static List<string> ExistingFolders(Places places) =>
    Shelves.AllFolders(places).Where(Directory.Exists)
      .SelectMany(shelf => Directory.EnumerateDirectories(shelf).Select(Path.GetFileName))
      .Where(name => SafeNames.Folder(name) == name)
      .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList()!;

  public static Plan Plan(IEnumerable<Suggestion> chosen, Planner planner) => planner.PlanMoves(chosen.Where(row => row.HasAny).Select(row =>
    new WantedMove(row.File.Path, row.Folder is null ? row.File.Shelf : Path.Combine(row.File.Shelf, row.Folder),
      row.Name ?? Path.GetFileName(row.File.Path), row.File.IsInstaller, row.File.Size, row.File.LastWrite)));
}

// What an installer says about itself. The file is read, never started.
sealed record InstallerDetails(string? Product, string? Company, string? Description, string? Version)
{
  public string? Summary
  {
    get
    {
      string text = string.Join("; ", new[] { Product, Company, Description, Version }.Where(part => !string.IsNullOrWhiteSpace(part)).Distinct());
      return text.Length == 0 ? null : text.Length <= 200 ? text : text.Substring(0, 200);
    }
  }

  // A setup program carries a version block. A Windows Installer package names its product and maker in its
  // summary, but its version lies deeper than is read here, so a package is never called already installed.
  public static InstallerDetails? Read(string path)
  {
    try
    {
      if (path.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
        return MsiSummary.Read(path) is { } summary ? new InstallerDetails(summary.Product, summary.Maker, null, null) : null;
      if (!Shelves.IsProgram(path)) return null;
      var info = FileVersionInfo.GetVersionInfo(path);
      return new InstallerDetails(info.ProductName, info.CompanyName, info.FileDescription, info.ProductVersion);
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
  }
}

static class FilingRules
{
  static readonly (string Folder, Regex Words)[] Topics =
  {
    ("Invoices", Words("invoice", "invoices", "receipt", "receipts", "bill", "facture", "amount due", "balance due")),
    ("Taxes", Words("tax", "taxes", "tax return", "notice of assessment", "t4", "t4a", "t1", "w-2", "1099", "1040")),
    ("Banking", Words("bank statement", "account statement", "mortgage", "loan", "credit card statement", "e-transfer")),
    ("Pay", Words("pay stub", "paystub", "payslip", "pay slip", "payroll", "earnings statement")),
    ("Insurance", Words("insurance", "policy number", "insured", "coverage", "deductible")),
    ("Contracts", Words("agreement", "contract", "lease", "nda", "non-disclosure", "terms and conditions")),
    ("Medical", Words("prescription", "medical", "clinic", "lab results", "vaccination", "immunization", "patient")),
    ("Travel", Words("boarding pass", "itinerary", "e-ticket", "flight", "hotel", "reservation", "booking confirmation")),
    ("Job applications", Words("resume", "r\u00E9sum\u00E9", "cv", "curriculum vitae", "cover letter")),
    ("Manuals", Words("manual", "user guide", "owner's guide", "quick start", "instructions", "handbook")),
    ("School", Words("transcript", "syllabus", "assignment", "diploma", "report card", "tuition")),
  };

  static readonly Regex CompanyEnding = new(@"[\s,]+(inc|incorporated|llc|l\.l\.c|ltd|limited|corp|corporation|co|company|gmbh|ag|s\.a|sa|s\.r\.o|oy|ab|bv|b\.v|pty|plc)\.?$",
    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

  static Regex Words(params string[] words) =>
    new(@"(?<![\p{L}\p{N}])(" + string.Join("|", words.Select(Regex.Escape)) + @")(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

  // A word in the name decides. The text alone must say it more than once.
  public static string? Topic(string name, string? text)
  {
    string whole = Path.GetFileNameWithoutExtension(name), stem = whole.Replace('_', ' ').Replace('-', ' ').Replace('.', ' ');
    string? best = null;
    int bestScore = 0;
    foreach (var (folder, words) in Topics)
    {
      var inText = text is null ? null : words.Matches(text);
      int different = inText?.Cast<Match>().Select(match => match.Value.ToLowerInvariant()).Distinct().Count() ?? 0;
      int score = (words.IsMatch(stem) || words.IsMatch(whole) ? 10 : 0) + different + Math.Min(2, (inText?.Count ?? 0) / 3);
      if (score > bestScore) (best, bestScore) = (folder, score);
    }
    return bestScore >= 2 ? best : null;
  }

  public static string? Publisher(string? company)
  {
    if (string.IsNullOrWhiteSpace(company)) return null;
    string name = company!.Trim();
    for (int pass = 0; pass < 2; pass++) name = CompanyEnding.Replace(name, "").Trim().TrimEnd(',');
    return SafeNames.Folder(name);
  }
}

// Folder and file names that came from outside: an assistant's answer or an installer's own description.
// Each is one plain, visible name, never a path, or it is refused.
static class SafeNames
{
  const int LongestFolder = 40, LongestFile = 100;

  static readonly char[] Forbidden = Path.GetInvalidFileNameChars();
  static readonly Regex Device = new(@"^(con|prn|aux|nul|com\d|lpt\d)(\..*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
  static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);

  public static string? Folder(string? name) => Clean(name, LongestFolder);

  // Keeps the file's own extension whatever the suggestion says.
  public static string? File(string? name, string original)
  {
    string extension = Path.GetExtension(original);
    if (name is not null && extension.Length > 0 && name.TrimEnd().EndsWith(extension, StringComparison.OrdinalIgnoreCase))
      name = name.TrimEnd().Substring(0, name.TrimEnd().Length - extension.Length);
    string? stem = Clean(name, LongestFile);
    return stem is null || string.Equals(stem + extension, original, StringComparison.OrdinalIgnoreCase) ? null : stem + extension;
  }

  static string? Clean(string? name, int longest)
  {
    if (name is null) return null;
    name = Spaces.Replace(name, " ").Trim().TrimEnd('.', ' ');
    bool isPlain = name.Length > 0 && name.Length <= longest && name.IndexOfAny(Forbidden) < 0 && name[0] is not ('.' or '~')
      && name.All(IsShown) && name.Any(char.IsLetterOrDigit) && !Device.IsMatch(name);
    return isPlain ? name : null;
  }

  // Letters that show nothing, or that turn the letters after them around, can make a name read as another one.
  static bool IsShown(char letter) => char.GetUnicodeCategory(letter) is not (UnicodeCategory.Control or UnicodeCategory.Format
    or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
    or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);
}
