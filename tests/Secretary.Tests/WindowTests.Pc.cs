using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Secretary.Core;
using Secretary.Interface;

namespace Secretary.Tests;

public partial class WindowTests
{
  static PcReport MadeUpPc(long browser)
  {
    static MemoryEntry Program(string name, string note, long size, int processes = 1) => new(MemoryKind.Program, name, note, size, processes, size);
    var entries = new List<MemoryEntry>
    {
      Program("Contoso Browser", "Contoso Ltd", browser, 23), Program("Fabrikam Photo Studio", "Photo editor, Fabrikam", 2200 * MB, 3), Program("Microsoft Word", "Microsoft Corporation", 410 * MB),
      Program("Northwind Chat", "Northwind Traders", 780 * MB, 6), Program("Tailspin Music", "Tailspin Toys", 320 * MB, 4), Program("Backup agent", "Wide World Importers", 95 * MB),
      new(MemoryKind.Windows, "Windows", "Desktop and services", 2900 * MB, 131), new(MemoryKind.Windows, "Compressed memory", "Data not used lately, squeezed to save room", 640 * MB),
      new(MemoryKind.Windows, "Core and drivers", "Windows parts that must stay loaded", 910 * MB),
      new(MemoryKind.Shared, "Shared", "Cannot be tied to one program", 1700 * MB),
    };
    var sticks = new[]
    {
      new MemorySlot("DIMM_A1", true, null, "", 0, 0, "", false), new MemorySlot("DIMM_A2", false, 16 * GB, "DDR5", 4800, 6000, "Contoso", false),
      new MemorySlot("DIMM_B1", true, null, "", 0, 0, "", false), new MemorySlot("DIMM_B2", false, 16 * GB, "DDR5", 4800, 6000, "Contoso", false),
    };
    SlotContent Slot(string name, string type, SlotState state, params PciPart[] parts) => new(new ExpansionSlot(name, type, SlotUsage.Unknown, null), state, parts);
    var slots = new SlotReport(new[]
    {
      Slot("PCIEX16_1", "PCIe x16", SlotState.Filled, new PciPart("Graphics", "Contoso Graphics 9070")), Slot("PCIEX1_1", "PCIe x1", SlotState.Empty),
      Slot("PCIEX16_2", "PCIe x4", SlotState.InUse), Slot("M2_1", "M.2", SlotState.Filled, new PciPart("SSD", "Fabrikam 990 2TB")), Slot("M2_2", "M.2", SlotState.Empty),
    }, new[] { new PciPart("Network", "Contoso Ethernet 2.5G"), new PciPart("Sound", "High Definition Audio Controller"), new PciPart("USB", "USB 3.2 controller", 2) }, 23);
    return new PcReport(new MemoryUse(32 * GB, 32 * GB - 300 * MB, entries.Sum(entry => entry.Size), entries.OrderByDescending(entry => entry.Size).ToList()), sticks, slots, false);
  }

  [Fact]
  public Task ThisPcShowsMemoryAndSlots() => OnScreen(isPreview: false, async window =>
  {
    var pc = Part<PcView>(window, "pcView");
    int reads = 0;
    long browser = 5 * GB;
    pc.Source = () =>
    {
      reads++;
      Assert.False(pc.Dispatcher.CheckAccess());
      return MadeUpPc(browser);
    };
    var opened = new List<string>();
    pc.OpenPage = opened.Add;
    Assert.Equal(0, reads);

    Part<RadioButton>(window, "pcTab").IsChecked = true;
    var users = Part<ListBox>(pc, "users");
    await Until(() => users.Items.Count > 0);
    Assert.Equal("14.7 GB of memory in use, 17.0 GB free", Part<TextBlock>(pc, "usage").Text);
    Assert.Equal("32 GB installed, 300 MB set aside for hardware", Part<TextBlock>(pc, "installed").Text);
    Assert.Equal(("Contoso Browser", "Contoso Ltd, 23 processes", "5.00 GB"), users.Items.Cast<MemoryItem>().Select(item => (item.Name, item.Note, item.SizeText)).First());
    Assert.Equal(new[] { "Empty", "16 GB DDR5", "Empty", "16 GB DDR5" }, Part<ItemsControl>(pc, "sticks").Items.Cast<PartItem>().Select(item => item.Content));
    Assert.Equal(new[] { "Contoso Graphics 9070", "Empty", "In use, contents unknown", "Fabrikam 990 2TB", "Empty" }, Part<ItemsControl>(pc, "slots").Items.Cast<PartItem>().Select(item => item.Content));
    Assert.Equal(new[] { "Network", "Sound", "USB", "Main board" }, Part<ItemsControl>(pc, "elsewhere").Items.Cast<PartItem>().Select(item => item.Place));
    await Picture(window, "pc-dark");
    Theme.Apply(isDark: false);
    await Picture(window, "pc-light");
    Theme.Apply(isDark: true);

    (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
    await Picture(window, "pc-narrow-dark");
    var parts = Part<ScrollViewer>(pc, "parts");
    Assert.Equal(0, parts.ScrollableWidth);
    parts.ScrollToEnd();
    await Picture(window, "pc-narrow-end-dark");

    // Coming back reads nothing again, Refresh does.
    Part<RadioButton>(window, "diskTab").IsChecked = true;
    Part<RadioButton>(window, "pcTab").IsChecked = true;
    await Settle();
    Assert.Equal(1, reads);
    browser = 1 * GB;
    var refresh = Part<Button>(pc, "refreshButton");
    refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await Until(() => refresh.IsEnabled);
    Assert.Equal((2, "Windows"), (reads, users.Items.Cast<MemoryItem>().First().Name));

    Part<Button>(pc, "startupButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Part<Button>(pc, "taskButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Assert.Equal(new[] { WindowsPages.StartupApps, WindowsPages.TaskManager }, opened);
    pc.OpenPage = _ => throw new Win32Exception("Made-up problem.");
    Part<Button>(pc, "taskButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Assert.Equal("Task Manager could not be opened. Made-up problem.", Part<TextBlock>(pc, "problem").Text);
  });

  [Fact]
  public Task ThisPcSaysWhenNothingIsReported() => OnScreen(isPreview: false, async window =>
  {
    var pc = Part<PcView>(window, "pcView");
    pc.Source = () => new PcReport(null, Array.Empty<MemorySlot>(), new SlotReport(Array.Empty<SlotContent>(), Array.Empty<PciPart>(), 0), false);
    Part<RadioButton>(window, "pcTab").IsChecked = true;
    await Until(() => Part<DockPanel>(pc, "content").IsVisible);
    Assert.Equal("Memory use could not be read", Part<TextBlock>(pc, "usage").Text);
    Assert.True(Part<TextBlock>(pc, "noSticks").IsVisible && Part<TextBlock>(pc, "noSlots").IsVisible);
    Assert.False(Part<StackPanel>(pc, "elsewherePart").IsVisible);
    await Picture(window, "pc-nothing-dark");
  });
}
