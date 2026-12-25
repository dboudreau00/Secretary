using Secretary.Core;
using Secretary.Interface;

namespace Secretary.Tests;

public class FileKindsTests
{
  [Theory]
  [InlineData("Lease.PDF", nameof(FileKind.Documents))]
  [InlineData("ChromeSetup.exe", nameof(FileKind.Installers))]
  [InlineData("chrome.exe", nameof(FileKind.Programs))]
  [InlineData("InstalledAppView.exe", nameof(FileKind.Programs))]
  [InlineData("uninstall.exe", nameof(FileKind.Programs))]
  [InlineData("bundle.msixbundle", nameof(FileKind.Installers))]
  [InlineData("disk.flat.vmdk", nameof(FileKind.DiskImages))]
  [InlineData("driver.sys", nameof(FileKind.Programs))]
  [InlineData("pagefile.sys", nameof(FileKind.Other))]
  [InlineData("README", nameof(FileKind.Other))]
  [InlineData("trailing.", nameof(FileKind.Other))]
  [InlineData("server.key", nameof(FileKind.Other))]
  public void KindFollowsTheName(string name, string kind) => Assert.Equal(kind, FileKinds.Of(name).ToString());

  [Theory]
  [InlineData("Foo Setup", true)]
  [InlineData("7-Zip Installer", true)]
  [InlineData("Windows Setup API", false)]
  [InlineData("Setup/Uninstall", false)]
  public void DescriptionsOfInstallers(string text, bool isInstaller) => Assert.Equal(isInstaller, FileKinds.IsInstallerName(text));

  [Theory]
  [InlineData(0, "0 B")]
  [InlineData(1023, "1.00 KB")]
  [InlineData(1536, "1.50 KB")]
  [InlineData(123_456_789, "118 MB")]
  [InlineData(1L << 40, "1.00 TB")]
  public void SizesReadLikeExplorer(long bytes, string text) => Assert.Equal(text, Wording.Bytes(bytes));
}
