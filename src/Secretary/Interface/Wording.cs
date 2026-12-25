using Secretary.Core;

namespace Secretary.Interface;

static class Wording
{
  static readonly string[] Units = { "B", "KB", "MB", "GB", "TB", "PB" };

  // Three significant figures in 1024-based units, as in Explorer.
  public static string Bytes(long bytes)
  {
    double amount = bytes;
    int unit = 0;
    while (amount >= 999.5 && unit < Units.Length - 1)
    {
      amount /= 1024;
      unit++;
    }
    string format = unit == 0 || amount >= 99.95 ? "N0" : amount >= 9.995 ? "N1" : "N2";
    return $"{amount.ToString(format)} {Units[unit]}";
  }

  public static string Percent(long part, long whole)
  {
    if (whole <= 0) return "0%";
    double percent = 100.0 * part / whole;
    return percent is > 0 and < 1 ? "under 1%" : $"{percent:N0}%";
  }

  public static string Count(int count, string singular, string plural) => count == 1 ? $"1 {singular}" : $"{count:N0} {plural}";

  public static string Files(int count) => Count(count, "file", "files");

  public static string Copies(int count) => Count(count, "copy", "copies");

  public static string DocumentsAndInstallers(int documents, int installers)
  {
    string first = Count(documents, "document", "documents"), second = Count(installers, "installer", "installers");
    return installers == 0 ? first : documents == 0 ? second : $"{first} and {second}";
  }

  public static string When(DateTime utc)
  {
    var local = utc.ToLocalTime();
    int daysAgo = (DateTime.Today - local.Date).Days;
    string day = daysAgo switch { 0 => "Today", 1 => "Yesterday", _ => local.ToString("d MMM yyyy") };
    return $"{day}, {local:t}";
  }

  public static string Outcome(IReadOnlyCollection<MoveRecord> records)
  {
    var done = records.Where(record => record.State == MoveState.Done).ToList();
    if (records.Count == 0) return "Nothing loose to organize";
    if (done.Count == 0) return "Nothing could be moved";
    int installers = done.Count(record => record.Move.IsInstaller);
    return $"Organized {DocumentsAndInstallers(done.Count - installers, installers)}";
  }
}
