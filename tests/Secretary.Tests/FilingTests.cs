using System.IO;
using System.IO.Compression;
using System.Text;
using Secretary.Core;

namespace Secretary.Tests;

public class FilingTests : IDisposable
{
  readonly Sandbox sandbox = new();
  public void Dispose() => sandbox.Dispose();

  List<Suggestion> Collect() => Filing.Collect(sandbox.Places, CancellationToken.None);

  Suggestion RowFor(string relative) => Collect().Single(row => row.File.Path == sandbox.PathOf(relative));

  [Theory]
  [InlineData("Invoice 20418.pdf", "Invoices")]
  [InlineData("2026-11_hydro_bill.pdf", "Invoices")]
  [InlineData("Boarding pass YHZ-YYZ.pdf", "Travel")]
  [InlineData("Car insurance.pdf", "Insurance")]
  [InlineData("Lease agreement 2026.pdf", "Contracts")]
  [InlineData("Cover letter.docx", "Job applications")]
  [InlineData("T4 2025.pdf", "Taxes")]
  [InlineData("Dishwasher manual.pdf", "Manuals")]
  [InlineData("Household budget.xlsx", null)]
  [InlineData("scan0001.pdf", null)]
  [InlineData("Billing address.txt", null)]
  [InlineData("Taxi.pdf", null)]
  public void TheNameDecidesTheTopic(string name, string? folder) => Assert.Equal(folder, FilingRules.Topic(name, null));

  [Fact]
  public void TheTextDecidesWhenItSaysItMoreThanOnce()
  {
    Assert.Equal("Invoices", FilingRules.Topic("scan0001.pdf", "Invoice 20418. Amount due 120.00. Thank you."));
    Assert.Null(FilingRules.Topic("scan0002.pdf", "We talked about the invoice at lunch."));
  }

  [Theory]
  [InlineData("Mozilla Corporation", "Mozilla")]
  [InlineData("Igor Pavlov", "Igor Pavlov")]
  [InlineData("VideoLAN", "VideoLAN")]
  [InlineData("Example Co., Ltd.", "Example")]
  [InlineData("", null)]
  [InlineData(@"..\..\Windows", null)]
  public void ThePublisherIsThePlainCompanyName(string company, string? folder) => Assert.Equal(folder, FilingRules.Publisher(company));

  [Theory]
  [InlineData("Invoices", "Invoices")]
  [InlineData("  Job   applications. ", "Job applications")]
  [InlineData(@"..\Startup", null)]
  [InlineData("a/b", null)]
  [InlineData(@"C:\Windows", null)]
  [InlineData("..", null)]
  [InlineData("CON", null)]
  [InlineData("nul.txt", null)]
  [InlineData(".hidden", null)]
  [InlineData("---", null)]
  [InlineData("A folder name that goes on for far longer than any folder should", null)]
  [InlineData("Invoices\u202Efdp", null)]
  [InlineData("In\u200Bvoices", null)]
  [InlineData("Factures re\u00E7ues", "Factures re\u00E7ues")]
  public void AFolderNameFromOutsideIsOnePlainName(string name, string? folder) => Assert.Equal(folder, SafeNames.Folder(name));

  [Theory]
  [InlineData("2026-11 Hydro bill", "2026-11 Hydro bill.pdf")]
  [InlineData("2026-11 Hydro bill.pdf", "2026-11 Hydro bill.pdf")]
  [InlineData("payload.exe", "payload.exe.pdf")]
  [InlineData("scan0001", null)]
  [InlineData(@"..\elsewhere", null)]
  [InlineData("", null)]
  public void ASuggestedNameKeepsTheExtension(string name, string? result) => Assert.Equal(result, SafeNames.File(name, "scan0001.pdf"));

  [Fact]
  public void OnlyFilesDirectlyOnAShelfAreListed()
  {
    sandbox.Write(@"Documents\PDFs\Invoice 1.pdf");
    sandbox.Write(@"Documents\PDFs\Invoices\Invoice 0.pdf");
    sandbox.Write(@"Documents\Taxes\Invoice 2.pdf");
    sandbox.Write(@"Downloads\Invoice 3.pdf");
    sandbox.Write(@"Documents\Text files\Ideas.txt", "ideas");
    sandbox.Write(@"Documents\PDFs\Empty.pdf", "");

    var rows = Collect();
    Assert.Equal(new[] { @"Documents\PDFs\Invoice 1.pdf", @"Documents\Text files\Ideas.txt" }, rows.Select(row => sandbox.Places.Shorten(row.File.Path)));
    Assert.Equal(("Invoices", Filing.Rules), (rows[0].Folder, rows[0].Source));
    Assert.False(rows[1].HasAny);
  }

  [Fact]
  public void AnInstallerGoesToItsPublisher()
  {
    string notepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
    sandbox.WriteBytes(@"Downloads\Installers\notepad-setup.exe", File.ReadAllBytes(notepad));
    sandbox.Write(@"Downloads\Installers\VLC.msi");

    Assert.Equal("Microsoft", RowFor(@"Downloads\Installers\notepad-setup.exe").Folder);
    Assert.Contains("Microsoft", RowFor(@"Downloads\Installers\notepad-setup.exe").File.Details);
    Assert.False(RowFor(@"Downloads\Installers\VLC.msi").HasAny);
  }

  [Theory]
  [InlineData("Firefox", "Mozilla Corporation", "141.0", "Mozilla Firefox (x64 en-US)", "Mozilla", "141.0.2", true)]
  [InlineData("Firefox", "Mozilla Corporation", "142.0", "Mozilla Firefox (x64 en-US)", "Mozilla", "141.0.2", false)]
  [InlineData("7-Zip", "Igor Pavlov", "24.09", "7-Zip 24.09 (x64)", "Igor Pavlov", "24.09", true)]
  [InlineData("VLC media player", "VideoLAN", "3.0.21", "VLC media player", "VideoLAN", "3.0.23", true)]
  [InlineData("Player", "Some Vendor", "1.0", "VLC media player", "VideoLAN", "3.0.23", false)]
  [InlineData("Office", "Microsoft Corporation", "16.0", "LibreOffice 25.2", "The Document Foundation", "25.2.1", false)]
  [InlineData("Firefox", "Mozilla Corporation", "", "Mozilla Firefox", "Mozilla", "141.0", false)]
  [InlineData("Firefox", "Mozilla Corporation", "141.0", "Mozilla Firefox", "Mozilla", "unknown", false)]
  [InlineData("", "Mozilla Corporation", "1.0", "Mozilla Maintenance Service", "Mozilla", "141.0", false)]
  [InlineData("64-bit Setup", "", "1.0", "Setup", "", "2.0", false)]
  public void AnInstallerIsDoneWhenTheSameProgramIsInstalledAsNewOrNewer(string product, string company, string version,
    string installedName, string publisher, string installedVersion, bool isCovered) =>
    Assert.Equal(isCovered, InstalledPrograms.Covers(new[] { new InstalledProgram(installedName, publisher, installedVersion) },
      new InstallerDetails(product, company, null, version)));

  [Fact]
  public void AnInstallerOfAnInstalledProgramIsFiledAsAlreadyInstalled()
  {
    string notepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
    string path = sandbox.WriteBytes(@"Downloads\Installers\notepad-setup.exe", File.ReadAllBytes(notepad));
    var details = InstallerDetails.Read(path)!;
    var installed = new[] { new InstalledProgram(details.Product!, "Microsoft Corporation", "99.0.0.0") };

    var row = Assert.Single(Filing.Collect(sandbox.Places, CancellationToken.None, installed));
    Assert.Equal((Filing.InstalledFolder, Filing.Installed), (row.Folder, row.Source));

    // An assistant does not get to change that.
    Assistant.Apply("""[{"id":1,"folder":"Microsoft","name":"Notepad"}]""", new[] { row }, new AssistantSettings { Provider = Provider.Claude });
    Assert.Equal((Filing.InstalledFolder, null, Filing.Installed), (row.Folder, row.Name, row.Source));

    var move = Assert.Single(Filing.Plan(new[] { row }, new Planner(sandbox.Places, sandbox.History(), new HashSet<string>())).Moves);
    Assert.Equal(sandbox.PathOf(@"Downloads\Installers\Already installed\notepad-setup.exe"), move.Target);
  }

  [Fact]
  public void TheListOfInstalledProgramsCanBeRead() => Assert.NotEmpty(InstalledPrograms.Read());

  [Fact]
  public void FilingMovesIntoAFolderOfTheShelfAndCanBeUndone()
  {
    string scan = sandbox.Write(@"Documents\PDFs\scan0001.pdf");
    string invoice = sandbox.Write(@"Documents\PDFs\Invoice 20418.pdf");
    sandbox.Write(@"Documents\PDFs\Invoices\2026-11 Hydro bill.pdf", "an older one");
    var rows = Collect();
    var row = rows.Single(row => row.File.Path == scan);
    (row.Folder, row.Name) = ("Invoices", "2026-11 Hydro bill.pdf");

    var history = sandbox.History();
    var plan = Filing.Plan(rows, new Planner(sandbox.Places, history, new HashSet<string>()));
    var run = history.Begin(plan.Moves);
    Mover.Execute(run, CancellationToken.None);

    Assert.True(File.Exists(sandbox.PathOf(@"Documents\PDFs\Invoices\Invoice 20418.pdf")));
    Assert.True(File.Exists(sandbox.PathOf(@"Documents\PDFs\Invoices\2026-11 Hydro bill (2).pdf")));
    Assert.Equal("an older one", File.ReadAllText(sandbox.PathOf(@"Documents\PDFs\Invoices\2026-11 Hydro bill.pdf")));
    Assert.Empty(Collect());

    Assert.Empty(Mover.Undo(run, run.Records));
    Assert.True(File.Exists(scan));
    Assert.True(File.Exists(invoice));

    // Put back: later filing leaves it there.
    var again = Filing.Plan(Collect(), new Planner(sandbox.Places, sandbox.History(), new HashSet<string>()));
    Assert.Empty(again.Moves);
    Assert.Equal(SkipReason.PutBack, Assert.Single(again.Skipped).Reason);
  }

  [Fact]
  public void AFileAShortcutOpensIsNotFiled()
  {
    string invoice = sandbox.Write(@"Documents\PDFs\Invoice 20418.pdf");
    Shell.CreateShortcut(sandbox.PathOf(@"Desktop\Invoice.lnk"), invoice);
    var plan = Filing.Plan(Collect(), new Planner(sandbox.Places, sandbox.History(), Shortcuts.Targets(sandbox.Places.ShortcutFolders)));
    Assert.Empty(plan.Moves);
    Assert.Equal(SkipReason.HasShortcut, Assert.Single(plan.Skipped).Reason);
  }

  [Fact]
  public void ANameAloneRenamesInPlace()
  {
    string scan = sandbox.Write(@"Documents\PDFs\scan0001.pdf");
    var row = Assert.Single(Collect());
    row.Name = "Hydro bill.pdf";
    var move = Assert.Single(Filing.Plan(new[] { row }, new Planner(sandbox.Places, sandbox.History(), new HashSet<string>())).Moves);
    Assert.Equal((scan, sandbox.PathOf(@"Documents\PDFs\Hydro bill.pdf")), (move.Source, move.Target));
  }

  // Reading documents

  [Fact]
  public void ReadsPlainTextAndWebPages()
  {
    Assert.Equal("Amount due: 40", DocumentText.Read(sandbox.Write(@"a.txt", "Amount   due:\r\n 40")));
    Assert.Equal("Invoice Total 40", DocumentText.Read(sandbox.Write(@"a.html", "<html><style>p{}</style><p>Invoice</p><b>Total&nbsp;40</b></html>")));
    Assert.Null(DocumentText.Read(sandbox.Write(@"a.bin", "nothing")));
    Assert.Null(DocumentText.Read(sandbox.Write(@"broken.docx", "not a zip")));
    Assert.Equal(10, DocumentText.Read(sandbox.Write(@"long.txt", new string('x', 9000)), limit: 10)!.Length);
  }

  [Fact]
  public void ReadsWordAndExcelFiles()
  {
    string word = Zip(@"a.docx", ("word/document.xml",
      "<w:document xmlns:w='urn:w'><w:body><w:p><w:r><w:t>Inv</w:t></w:r><w:r><w:t>oice 20418</w:t></w:r></w:p><w:p><w:r><w:t>Amount due</w:t></w:r></w:p></w:body></w:document>"),
      ("word/styles.xml", "<x>ignored</x>"));
    Assert.Equal("Invoice 20418 Amount due", DocumentText.Read(word));

    string sheet = Zip(@"a.xlsx", ("xl/sharedStrings.xml", "<sst xmlns='urn:s'><si><t>Rent</t></si><si><t>Hydro</t></si></sst>"));
    Assert.Equal("Rent Hydro", DocumentText.Read(sheet));
  }

  [Fact]
  public void AnXmlFileWithADocumentTypeIsNotRead()
  {
    string word = Zip(@"a.docx", ("word/document.xml", "<!DOCTYPE d [<!ENTITY a 'aaaa'>]><d>&a;</d>"));
    Assert.Null(DocumentText.Read(word));
  }

  [Fact]
  public void ReadsTheTitleAndPlainTextOfAPdf()
  {
    byte[] packed;
    using (var buffer = new MemoryStream())
    {
      buffer.Write(new byte[] { 0x78, 0x9C }, 0, 2);
      using (var deflate = new DeflateStream(buffer, CompressionMode.Compress, leaveOpen: true))
      {
        byte[] page = Encoding.ASCII.GetBytes("BT /F1 12 Tf [(Amount) -250 (due) -250 (120.00)] TJ ET");
        deflate.Write(page, 0, page.Length);
      }
      packed = buffer.ToArray();
    }
    var pdf = new MemoryStream();
    void Add(string text) { byte[] bytes = Encoding.ASCII.GetBytes(text); pdf.Write(bytes, 0, bytes.Length); }
    Add("%PDF-1.4\n1 0 obj\n<< /Title (Hydro \\(power\\) bill) >>\nendobj\n");
    Add("2 0 obj\n<< /Length 30 >>\nstream\nBT (Invoice 20418) Tj ET\nendstream\nendobj\n");
    Add($"3 0 obj\n<< /Length {packed.Length} /Filter /FlateDecode >>\nstream\n");
    pdf.Write(packed, 0, packed.Length);
    Add("\nendstream\nendobj\n4 0 obj\n<< /Subtype /Image /Length 9 >>\nstream\n(skip) Tj\nendstream\nendobj\n%%EOF");

    Assert.Equal("Hydro (power) bill. Invoice 20418 Amount due 120.00", DocumentText.Read(sandbox.WriteBytes(@"a.pdf", pdf.ToArray())));
    Assert.Null(DocumentText.Read(sandbox.Write(@"b.pdf", "not a pdf")));
  }

  [Fact]
  public void AProtectedPdfGivesNothing()
  {
    string pdf = "%PDF-1.6\n1 0 obj\n<< /Title (\\237\\021scrambled) >>\nendobj\ntrailer << /Encrypt 5 0 R >>\n2 0 obj\n<< >>\nstream\nBT (Invoice 20418) Tj ET\nendstream\n";
    Assert.Null(DocumentText.Read(sandbox.Write(@"a.pdf", pdf)));
  }

  // Windows Installer packages

  [Theory]
  [InlineData(0)]
  [InlineData(5000)]
  public void ReadsTheProductAndMakerOfAnInstallerPackage(int paddedTo)
  {
    string package = sandbox.WriteBytes(@"Downloads\Installers\vlc-3.0.23-win64.msi", CompoundFile.Of(CompoundFile.Summary("VLC media player", "VideoLAN", paddedTo)));
    Assert.Equal(("VLC media player", "VideoLAN"), MsiSummary.Read(package));

    var row = RowFor(@"Downloads\Installers\vlc-3.0.23-win64.msi");
    Assert.Equal(("VideoLAN", Filing.Rules, "VLC media player; VideoLAN"), (row.Folder, row.Source, row.File.Details));
  }

  [Fact]
  public void APackageWithoutAMakerGivesNoFolder()
  {
    string package = sandbox.WriteBytes(@"Downloads\Installers\tool.msi", CompoundFile.Of(CompoundFile.Summary("Tool", null, 0)));
    Assert.Equal(("Tool", null), MsiSummary.Read(package));
    Assert.False(RowFor(@"Downloads\Installers\tool.msi").HasAny);
  }

  [Fact]
  public void ADamagedPackageGivesNothingAndEnds()
  {
    byte[] good = CompoundFile.Of(CompoundFile.Summary("VLC media player", "VideoLAN", 0));
    Assert.Null(MsiSummary.Read(sandbox.Write(@"text.msi", "not a package")));
    Assert.Null(MsiSummary.Read(sandbox.WriteBytes(@"short.msi", good.Take(700).ToArray())));

    // Every chain made to point at itself, and every length made huge: reading must still come to an end.
    var random = new Random(20418);
    for (int round = 0; round < 300; round++)
    {
      byte[] bad = (byte[])good.Clone();
      for (int change = 0; change < 1 + round % 6; change++)
      {
        int at = random.Next(8, bad.Length - 4);
        byte[] value = BitConverter.GetBytes(random.Next(4) switch { 0 => 0u, 1 => 1u, 2 => 0xFFFFFFF0u, _ => (uint)random.Next() });
        Buffer.BlockCopy(value, 0, bad, at - at % 4, 4);
      }
      var result = MsiSummary.Read(sandbox.WriteBytes(@"bad.msi", bad));
      Assert.True(result is null || (result.Value.Product?.Length ?? 0) <= 200);
    }
  }

  [Fact]
  public void ReadsThePackagesWindowsKeepsOnThisPc()
  {
    string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer");
    List<string> packages;
    try { packages = Directory.EnumerateFiles(folder, "*.msi").Take(8).ToList(); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return; }
    if (packages.Count == 0) return;

    var read = packages.Select(MsiSummary.Read).ToList();
    Assert.All(read, summary => Assert.NotNull(summary));
    Assert.Contains(read, summary => FilingRules.Publisher(summary!.Value.Maker) is not null);
  }

  string Zip(string relative, params (string Name, string Content)[] entries)
  {
    string path = sandbox.Write(relative);
    using var stream = new FileStream(path, FileMode.Create);
    using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
    foreach (var (name, content) in entries)
    {
      using var writer = new StreamWriter(zip.CreateEntry(name).Open());
      writer.Write(content);
    }
    return path;
  }
}
