using System.Diagnostics;
using System.IO;
using System.Text;
using Secretary.Core;

namespace Secretary.Tests;

public class PlannerTests : IDisposable
{
  readonly Sandbox sandbox = new();
  public void Dispose() => sandbox.Dispose();

  string? TargetOf(string source)
  {
    string path = sandbox.PathOf(source);
    var move = sandbox.Plan().Moves.SingleOrDefault(move => move.Source == path);
    return move is null ? null : sandbox.Places.Shorten(move.Target);
  }

  SkipReason? ReasonFor(string source)
  {
    var plan = sandbox.Plan();
    string path = sandbox.PathOf(source);
    Assert.DoesNotContain(plan.Moves, move => move.Source == path);
    return plan.Skipped.SingleOrDefault(file => file.Path == path)?.Reason;
  }

  [Theory]
  [InlineData(@"Desktop\Lease.pdf", @"Documents\PDFs\Lease.pdf")]
  [InlineData(@"Downloads\Letter.DOCX", @"Documents\Word documents\Letter.DOCX")]
  [InlineData(@"Documents\Budget.xlsx", @"Documents\Spreadsheets\Budget.xlsx")]
  [InlineData(@"Downloads\Pitch.pptx", @"Documents\Presentations\Pitch.pptx")]
  [InlineData(@"notes.txt", @"Documents\Text files\notes.txt")]
  [InlineData(@"Pictures\Manual.epub", @"Documents\eBooks\Manual.epub")]
  [InlineData(@"Music\Booklet.pdf", @"Documents\PDFs\Booklet.pdf")]
  [InlineData(@"Downloads\Node.msi", @"Downloads\Installers\Node.msi")]
  [InlineData(@"Desktop\ChromeSetup.exe", @"Downloads\Installers\ChromeSetup.exe")]
  [InlineData(@"Downloads\game.apk", @"Downloads\Installers\Android\game.apk")]
  [InlineData(@"Downloads\tool.dmg", @"Downloads\Installers\Mac\tool.dmg")]
  [InlineData(@"Downloads\tool.deb", @"Downloads\Installers\Linux\tool.deb")]
  [InlineData(@"Desktop\Résumé – 履歴書.pdf", @"Documents\PDFs\Résumé – 履歴書.pdf")]
  public void LooseFilesGoToTheirShelf(string source, string target)
  {
    sandbox.Write(source);
    Assert.Equal(target, TargetOf(source));
  }

  [Theory]
  [InlineData(@"Documents\Taxes\2026\Return.pdf")]
  [InlineData(@"Downloads\Printer driver\setup.exe")]
  [InlineData(@"Desktop\Work\Plan.docx")]
  [InlineData(@"Downloads\photo.jpg")]
  [InlineData(@"Downloads\backup.zip")]
  [InlineData(@"Desktop\server.key")]
  [InlineData(@"Desktop\passwords.kdbx")]
  [InlineData(@"Documents\mail.pst")]
  [InlineData(@"requirements.txt")]
  [InlineData(@".notes.txt")]
  [InlineData(@"Desktop\~$Plan.docx")]
  public void OtherFilesAreNotConsidered(string source)
  {
    sandbox.Write(source);
    var plan = sandbox.Plan();
    Assert.Empty(plan.Moves);
    Assert.Empty(plan.Skipped);
  }

  [Fact]
  public void OneDriveRootCountsAsLoose()
  {
    sandbox.Write(@"OneDrive - Contoso\Welcome.pdf");
    Assert.Equal(@"Documents\PDFs\Welcome.pdf", TargetOf(@"OneDrive - Contoso\Welcome.pdf"));
  }

  [Fact]
  public void HiddenFilesAreIgnored()
  {
    string path = sandbox.Write(@"Desktop\Hidden.pdf");
    File.SetAttributes(path, FileAttributes.Hidden);
    Assert.Null(ReasonFor(@"Desktop\Hidden.pdf"));
  }

  [Fact]
  public void SameNamesGetNumbers()
  {
    sandbox.Write(@"Documents\PDFs\Report.pdf", "already there");
    sandbox.Write(@"Desktop\Report.pdf", "desktop");
    sandbox.Write(@"Downloads\report.pdf", "downloads");
    var targets = sandbox.Plan().Moves.Select(move => sandbox.Places.Shorten(move.Target)).ToList();
    Assert.Equal(new[] { @"Documents\PDFs\Report (2).pdf", @"Documents\PDFs\report (3).pdf" }, targets);
  }

  [Fact]
  public void CloudOnlyFilesStay()
  {
    string path = sandbox.Write(@"Desktop\Cloud.pdf");
    File.SetAttributes(path, FileAttributes.Offline);
    Assert.Equal(SkipReason.CloudOnly, ReasonFor(@"Desktop\Cloud.pdf"));
  }

  [Theory]
  [InlineData(".part")]
  [InlineData(".crdownload")]
  public void UnfinishedDownloadsStay(string suffix)
  {
    sandbox.Write(@"Downloads\Movie guide.pdf");
    sandbox.Write(@"Downloads\Movie guide.pdf" + suffix);
    Assert.Equal(SkipReason.Downloading, ReasonFor(@"Downloads\Movie guide.pdf"));
  }

  [Fact]
  public void EmptyFilesStay()
  {
    sandbox.Write(@"Downloads\Empty.pdf", "");
    Assert.Equal(SkipReason.Empty, ReasonFor(@"Downloads\Empty.pdf"));
  }

  [Theory]
  [InlineData(FileShare.Read)]
  [InlineData(FileShare.ReadWrite | FileShare.Delete)]
  public void OpenFilesStay(FileShare share)
  {
    string path = sandbox.Write(@"Desktop\Open.docx");
    using (new FileStream(path, FileMode.Open, FileAccess.Read, share))
      Assert.Equal(SkipReason.InUse, ReasonFor(@"Desktop\Open.docx"));
    Assert.Equal(@"Documents\Word documents\Open.docx", TargetOf(@"Desktop\Open.docx"));
  }

  [Fact]
  public void ARunningInstallerStays()
  {
    string path = sandbox.PathOf(@"Downloads\Something-setup.exe");
    File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), path);
    using var process = Process.Start(new ProcessStartInfo(path, "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!;
    try { Assert.Equal(SkipReason.InUse, ReasonFor(@"Downloads\Something-setup.exe")); }
    finally
    {
      process.Kill();
      process.WaitForExit();
    }
  }

  [Theory]
  [InlineData("Budget.xlsx")]
  [InlineData("Бюджет 予算.xlsx")]
  public void FilesWithAShortcutStay(string name)
  {
    string target = sandbox.Write(@"Documents\" + name);
    Shell.CreateShortcut(sandbox.PathOf(@"Desktop\Budget.lnk"), target);
    Assert.Equal(SkipReason.HasShortcut, ReasonFor(@"Documents\" + name));
  }

  [Fact]
  public void AProgramIsNotAnInstaller()
  {
    File.Copy(Path.Combine(Environment.SystemDirectory, "notepad.exe"), sandbox.PathOf(@"Downloads\putty.exe"));
    Assert.Equal(SkipReason.NotInstaller, ReasonFor(@"Downloads\putty.exe"));
  }

  [Theory]
  [InlineData(".wixburn", "", true)]
  [InlineData(".rsrc", "<assemblyIdentity name=\"Nullsoft.NSIS.exehead\"/>", true)]
  [InlineData(".rsrc", "<assemblyIdentity name=\"JR.Inno.Setup\"/>", true)]
  [InlineData(".rsrc", "<assemblyIdentity name=\"Some.App\"/>", false)]
  [InlineData(".text", "JR.Inno.Setup", false)]
  [InlineData(".rdata", "S\0q\0u\0i\0r\0r\0e\0l\0T\0e\0m\0p\0", true)]
  public void SetupEnginesAreRecognized(string section, string content, bool isInstaller)
  {
    sandbox.WriteBytes(@"Downloads\7z2600-x64.exe", MiniProgram(section, content));
    if (isInstaller) Assert.Equal(@"Downloads\Installers\7z2600-x64.exe", TargetOf(@"Downloads\7z2600-x64.exe"));
    else Assert.Equal(SkipReason.NotInstaller, ReasonFor(@"Downloads\7z2600-x64.exe"));
  }

  [Theory]
  [InlineData("MZ")]
  [InlineData("not a program at all")]
  public void DamagedProgramsDoNotStopTheRun(string content)
  {
    sandbox.Write(@"Downloads\broken.exe", content);
    sandbox.Write(@"Downloads\Fine.pdf");
    Assert.Equal(SkipReason.NotInstaller, ReasonFor(@"Downloads\broken.exe"));
    Assert.NotNull(TargetOf(@"Downloads\Fine.pdf"));
  }

  [Fact]
  public void AGitRepositoryOnTheDesktopStays()
  {
    Directory.CreateDirectory(sandbox.PathOf(@"Desktop\.git"));
    sandbox.Write(@"Desktop\Readme.md");
    Assert.Equal(SkipReason.InProject, ReasonFor(@"Desktop\Readme.md"));
  }

  [Fact]
  public void NamesThatWouldBeTooLongStay()
  {
    int room = 258 - sandbox.PathOf(@"Desktop\").Length;
    string name = new string('n', room - 4) + ".pdf";
    sandbox.Write(@"Desktop\" + name);
    Assert.Equal(SkipReason.PathTooLong, ReasonFor(@"Desktop\" + name));
  }

  [Fact]
  public void AFolderPlanTakesOnlyThatFolder()
  {
    sandbox.Write(@"Documents\Old\a.pdf");
    sandbox.Write(@"Documents\Old\deeper\b.pdf");
    sandbox.Write(@"Desktop\c.pdf");
    var plan = new Planner(sandbox.Places, sandbox.History(), new HashSet<string>()).PlanFolder(sandbox.PathOf(@"Documents\Old"));
    Assert.Equal(sandbox.PathOf(@"Documents\Old\a.pdf"), Assert.Single(plan.Moves).Source);
  }

  static byte[] MiniProgram(string section, string content)
  {
    var file = new byte[1024 + content.Length];
    Encoding.ASCII.GetBytes("MZ").CopyTo(file, 0);
    BitConverter.GetBytes(128).CopyTo(file, 60);
    BitConverter.GetBytes(0x4550).CopyTo(file, 128);
    BitConverter.GetBytes((ushort)1).CopyTo(file, 134);
    BitConverter.GetBytes((ushort)240).CopyTo(file, 148);
    int table = 128 + 24 + 240;
    Encoding.ASCII.GetBytes(section).CopyTo(file, table);
    BitConverter.GetBytes((uint)content.Length).CopyTo(file, table + 16);
    BitConverter.GetBytes(1024u).CopyTo(file, table + 20);
    Encoding.ASCII.GetBytes(content).CopyTo(file, 1024);
    return file;
  }
}
