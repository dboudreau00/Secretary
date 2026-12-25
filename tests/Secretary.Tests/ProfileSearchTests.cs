using Secretary.Core;

namespace Secretary.Tests;

public class ProfileSearchTests : IDisposable
{
  readonly Sandbox sandbox = new();
  public void Dispose() => sandbox.Dispose();

  [Fact]
  public void FindsWhatIsFiledAwayAndPassesOverWholeFolders()
  {
    sandbox.Write(@"Documents\Taxes\2026\return.pdf");
    sandbox.Write(@"Documents\Taxes\2026\receipts.xlsx");
    sandbox.Write(@"Downloads\Printer\driver-setup.exe");
    sandbox.Write(@"Custom\deep\er\story.docx");

    sandbox.Write(@"Desktop\loose.pdf");
    sandbox.Write(@"Documents\PDFs\sorted.pdf");
    sandbox.Write(@"Downloads\Installers\sorted.msi");
    sandbox.Write(@"AppData\Local\App\help.pdf");
    sandbox.Write(@".config\readme.txt");
    sandbox.Write(@"source\site\package.json");
    sandbox.Write(@"source\site\docs\guide.pdf");
    sandbox.Write(@"Desktop\Tor\browser.exe");
    sandbox.Write(@"Desktop\Tor\library.dll");
    sandbox.Write(@"Desktop\Tor\manual\help.pdf");
    sandbox.Write(@"Documents\Virtual Machines\Win\Win.vmx");
    sandbox.Write(@"Documents\Virtual Machines\Win\notes.txt");
    sandbox.Write(@"Downloads\Office\office.msi");
    sandbox.Write(@"Downloads\Office\data1.cab");

    var finds = ProfileSearch.Run(sandbox.Places, CancellationToken.None)
      .ToDictionary(find => sandbox.Places.Shorten(find.Path), find => (find.Documents, find.Installers));

    Assert.Equal(new Dictionary<string, (int, int)>
    {
      [@"Documents\Taxes\2026"] = (2, 0),
      [@"Downloads\Printer"] = (0, 1),
      [@"Custom\deep\er"] = (1, 0),
    }, finds);
  }
}

public class DesktopUserTests
{
  // Runs in the developer's own session and only reads.
  [Fact]
  public void FindsTheSignedInUserAndTheirFolders()
  {
    using var user = DesktopUser.Find();
    if (user is null) return;
    string name = user.Run(() => System.Security.Principal.WindowsIdentity.GetCurrent().Name);
    Assert.Equal(System.Security.Principal.WindowsIdentity.GetCurrent().Name, name);

    var places = Places.Of(user);
    Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), places.Profile);
    Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), places.Documents);
    Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), places.Desktop);
    Assert.Contains(places.Downloads, places.LandingFolders());
  }
}
