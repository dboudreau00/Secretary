using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Secretary.Core;

sealed record InstalledProgram(string Name, string Publisher, string Version);

// The programs Windows lists under Settings, Apps. Used to tell that an installer has done its job.
static class InstalledPrograms
{
  const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

  static readonly Regex NotWord = new(@"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant);
  static readonly Regex Number = new(@"\d+(\.\d+){1,3}", RegexOptions.CultureInvariant);
  static readonly HashSet<string> Noise = new(StringComparer.Ordinal)
  {
    "x64", "x86", "amd64", "arm64", "win64", "win32", "64", "32", "bit", "setup", "installer", "en", "us", "the",
    "inc", "llc", "ltd", "corp", "corporation", "gmbh", "company", "co",
  };

  // For everyone on the PC, and for the user whose rights this thread has.
  public static List<InstalledProgram> Read()
  {
    var found = new List<InstalledProgram>();
    foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
      using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view)) Add(machine, Uninstall, found);
    using var identity = WindowsIdentity.GetCurrent();
    if (identity.User is { } user)
      using (var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Default)) Add(users, user.Value + '\\' + Uninstall, found);
    return found;
  }

  static void Add(RegistryKey root, string path, List<InstalledProgram> found)
  {
    try
    {
      using var list = root.OpenSubKey(path);
      if (list is null) return;
      foreach (string name in list.GetSubKeyNames())
      {
        using var entry = list.OpenSubKey(name);
        if (entry?.GetValue("DisplayName") is string program && entry.GetValue("DisplayVersion") is string version)
          found.Add(new InstalledProgram(program, entry.GetValue("Publisher") as string ?? "", version));
      }
    }
    catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException) { }
  }

  // True when the same program is installed in this version or a newer one. The names must be the same, or the
  // installed name must hold the product name and come from the same publisher. A doubt means no.
  public static bool Covers(IReadOnlyList<InstalledProgram> installed, InstallerDetails details)
  {
    var product = Words(details.Product);
    var company = Words(details.Company);
    if (string.Concat(product).Length < 3 || VersionOf(details.Version) is not { } offered) return false;
    return installed.Any(program =>
    {
      var name = Words(program.Name);
      bool isSame = name.SequenceEqual(product) || Holds(name, product) && Words(program.Publisher).Intersect(company).Any();
      return isSame && VersionOf(program.Version) is { } present && present >= offered;
    });
  }

  static List<string> Words(string? text) =>
    NotWord.Split((text ?? "").ToLowerInvariant()).Where(word => word.Length > 0 && !Noise.Contains(word) && !word.All(char.IsDigit)).ToList();

  static bool Holds(List<string> name, List<string> product) =>
    Enumerable.Range(0, Math.Max(0, name.Count - product.Count + 1)).Any(start => name.Skip(start).Take(product.Count).SequenceEqual(product));

  static Version? VersionOf(string? text) =>
    text is not null && Number.Match(text) is { Success: true } match && Version.TryParse(match.Value, out var version) ? version : null;
}
