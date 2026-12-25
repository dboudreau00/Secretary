using System.IO;
using System.Text;
using Secretary.Core;
using Secretary.Interface;

namespace Secretary.Tests;

// Made-up firmware tables, processes and cards. Nothing in here was read from a real PC.
public class PcTests
{
  const long GB = 1L << 30, MB = 1L << 20;

  // Firmware

  static byte[] Table(params byte[][] entries)
  {
    byte[] body = entries.SelectMany(entry => entry).ToArray();
    return new byte[] { 0, 3, 4, 0 }.Concat(BitConverter.GetBytes(body.Length)).Concat(body).ToArray();
  }

  static byte[] Entry(byte type, int length, string[] texts, params (int Offset, long Value, int Size)[] fields)
  {
    var data = new byte[length];
    (data[0], data[1]) = (type, (byte)length);
    foreach (var (offset, value, size) in fields) Array.Copy(BitConverter.GetBytes(value), 0, data, offset, size);
    var tail = texts.SelectMany(text => Encoding.UTF8.GetBytes(text).Append((byte)0)).Append((byte)0);
    return data.Concat(texts.Length == 0 ? new byte[] { 0, 0 } : tail).ToArray();
  }

  static byte[] Stick(string name, int size, int rated = 0, int running = 0, string maker = "Contoso", int type = 0x22, long extended = 0, string bank = "", int array = 0) =>
    Entry(17, 0x5C, new[] { name, bank.Length > 0 ? bank : "BANK 0", maker, "SERIAL-MADE-UP" }, (4, array, 2), (0x0C, size, 2), (0x0E, 9, 1), (0x10, 1, 1), (0x11, 2, 1),
      (0x12, type, 1), (0x15, rated, 2), (0x17, 3, 1), (0x18, 4, 1), (0x1C, extended, 4), (0x20, running, 2));

  static byte[] Slot(string name, int usage, int bus, int device, int function = 0, int type = 0xB6, int width = 0x0D) =>
    Entry(9, 0x11, new[] { name }, (4, 1, 1), (5, type, 1), (6, width, 1), (7, usage, 1), (0x0F, bus, 1), (0x10, device << 3 | function, 1));

  [Fact]
  public void MemorySlotsAreReadWithSizeSpeedAndMaker()
  {
    var sticks = new Smbios(Table(
      Stick("DIMM_A1", 0),
      Stick("DIMM_A2", 0x7FFF, 6000, 4800, "Contoso  Memory ", extended: 48 * 1024),
      Stick("DIMM_B1", 0xFFFF, 0, 0, "To Be Filled By O.E.M."),
      Stick("DIMM_B2", 16 * 1024, 3200, 1600, "80CE000080CE", 0x1A))).MemorySlots();

    Assert.Equal(new[] { true, false, false, false }, sticks.Select(stick => stick.IsEmpty));
    Assert.Equal(new MemorySlot("DIMM_A2", false, 48 * GB, "DDR5", 4800, 6000, "Contoso Memory", false), sticks[1]);
    Assert.Equal((null, ""), (sticks[2].Size, sticks[2].Maker));
    Assert.Equal((16 * GB, "DDR4", 3200, "Samsung"), (sticks[3].Size!.Value, sticks[3].Type, sticks[3].Speed, sticks[3].Maker));
    Assert.DoesNotContain("SERIAL", string.Join(" ", sticks));
  }

  [Fact]
  public void SlotsWithTheSameNameAreToldApartAndTheFirmwareChipIsLeftOut()
  {
    var sticks = new Smbios(Table(
      Entry(16, 0x17, Array.Empty<string>(), (2, 0x10, 2), (5, 3, 1)),
      Entry(16, 0x17, Array.Empty<string>(), (2, 0x11, 2), (5, 5, 1)),
      Stick("DIMM 0", 8192, bank: "P0 CHANNEL A", array: 0x10),
      Stick("DIMM 0", 8192, bank: "P0 CHANNEL B", array: 0x10),
      Stick("BIOS", 16, array: 0x11))).MemorySlots();
    Assert.Equal(new[] { "DIMM 0, P0 CHANNEL A", "DIMM 0, P0 CHANNEL B" }, sticks.Select(stick => stick.Name));
  }

  [Fact]
  public void DamagedTablesNeverReadPastTheirEnd()
  {
    byte[] whole = Table(Stick("DIMM_A1", 8192, 3200, 3200), Slot("PCIEX16_1", 4, 1, 0), Entry(127, 4, Array.Empty<string>()));
    static void ReadAll(byte[] table)
    {
      var firmware = new Smbios(table);
      Assert.InRange(firmware.MemorySlots().Count + firmware.ExpansionSlots().Count, 0, table.Length);
      Assert.InRange(firmware.IsVirtual ? 1 : 0, 0, 1);
    }
    for (int length = 0; length <= whole.Length; length++) ReadAll(whole.Take(length).ToArray());

    var random = new Random(7);
    for (int round = 0; round < 5000; round++)
    {
      var damaged = (byte[])whole.Clone();
      for (int change = random.Next(1, 12); change > 0; change--) damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
      ReadAll(damaged);
    }
    byte[] endless = (byte[])whole.Clone();
    for (int at = 4; at < 8; at++) endless[at] = 0xFF;
    Assert.Single(new Smbios(endless).MemorySlots());
  }

  [Fact]
  public void ShortOldEntriesReadAsNotReported()
  {
    var old = new Smbios(Table(Entry(17, 0x15, new[] { "J1" }, (0x0C, 512, 2), (0x10, 1, 1)), Entry(9, 0x0D, new[] { "PCI1" }, (4, 1, 1), (5, 6, 1), (7, 3, 1))));
    Assert.Equal(new MemorySlot("J1", false, 512 * MB, "", 0, 0, "", false), Assert.Single(old.MemorySlots()));
    Assert.Equal(new ExpansionSlot("PCI1", "PCI", SlotUsage.Empty, null), Assert.Single(old.ExpansionSlots()));
  }

  [Theory]
  [InlineData("  Two   words\t", "Two words")]
  [InlineData("evil\u202Egpj.exe", "evilgpj.exe")]
  [InlineData("line\r\nbreak", "line break")]
  [InlineData(null, "")]
  public void NamesAreMadeSafeToShow(string? text, string expected) => Assert.Equal(expected, Smbios.Readable(text));

  // Slots

  static PciDevice Card(uint node, uint parent, int bus, int device, int function, int kind, int subclass, string name, params string[] drives) =>
    new(node, parent, new PciAddress(bus, device, function), kind, subclass, name, drives);
  static PciDevice Port(uint node, int device, int function = 0, int bus = 0, uint parent = 1) => Card(node, parent, bus, device, function, 6, 4, "Root port");
  static ExpansionSlot At(string name, SlotUsage usage, int bus, int device, int function = 0) => new(name, "PCIe x16", usage, new PciAddress(bus, device, function));

  static SlotContent Only(SlotReport report) => Assert.Single(report.Slots);

  [Fact]
  public void ACardIsFoundThroughThePortOfItsSlotAndByItsOwnAddress()
  {
    var devices = new[]
    {
      Port(10, 1), Card(11, 10, 1, 0, 1, 4, 3, "Card sound"), Card(12, 10, 1, 0, 0, 3, 0, "Contoso Graphics 9"),
      Port(20, 6), Card(21, 20, 2, 0, 0, 1, 8, "Standard NVM Express Controller", "Contoso SSD 2TB"),
      Port(30, 7), Card(31, 1, 0, 31, 3, 4, 3, "Board sound"), Card(32, 1, 0, 31, 0, 6, 1, "Bridge to old parts"),
    };
    var report = PciSlots.Match(new[] { At("X16", SlotUsage.InUse, 0, 1), At("M2", SlotUsage.InUse, 2, 0), At("X1", SlotUsage.Empty, 0, 7) }, devices);

    Assert.Equal(new[] { SlotState.Filled, SlotState.Filled, SlotState.Empty }, report.Slots.Select(slot => slot.State));
    Assert.Equal(new PciPart("Graphics", "Contoso Graphics 9"), Assert.Single(report.Slots[0].Parts));
    Assert.Equal(new PciPart("SSD", "Contoso SSD 2TB"), Assert.Single(report.Slots[1].Parts));
    Assert.Equal(new PciPart("Sound", "Board sound"), Assert.Single(report.Elsewhere));
    Assert.Equal(4, report.BoardParts);
  }

  [Fact]
  public void DoubtMeansNoNameAndTheCardIsListedElsewhere()
  {
    var graphics = Card(12, 10, 1, 0, 0, 3, 0, "Contoso Graphics 9");
    var devices = new[] { Port(10, 1), graphics };

    // Two slots with one address, and two slots that lead to one card.
    foreach (var slots in new[]
    {
      new[] { At("A", SlotUsage.InUse, 0, 1), At("B", SlotUsage.InUse, 0, 1) },
      new[] { At("A", SlotUsage.InUse, 0, 1), At("B", SlotUsage.InUse, 1, 0) },
    })
    {
      var report = PciSlots.Match(slots, devices);
      Assert.All(report.Slots, slot => Assert.Equal((SlotState.InUse, 0), (slot.State, slot.Parts.Count)));
      Assert.Equal("Contoso Graphics 9", Assert.Single(report.Elsewhere).Name);
    }

    // The firmware says empty, Windows sees a card at that address.
    Assert.Equal(SlotState.Unknown, Only(PciSlots.Match(new[] { At("A", SlotUsage.Empty, 1, 0) }, devices)).State);
    // Nothing at the address, no address, and an address on the main board itself.
    Assert.Equal(SlotState.Unknown, Only(PciSlots.Match(new[] { At("A", SlotUsage.InUse, 9, 0) }, devices)).State);
    Assert.Equal(SlotState.InUse, Only(PciSlots.Match(new[] { new ExpansionSlot("A", "", SlotUsage.InUse, null) }, devices)).State);
    Assert.Equal(SlotState.Unknown, Only(PciSlots.Match(new[] { new ExpansionSlot("A", "", SlotUsage.Unknown, null) }, devices)).State);
    Assert.Equal(SlotState.InUse, Only(PciSlots.Match(new[] { At("A", SlotUsage.InUse, 0, 2) }, new[] { Card(5, 1, 0, 2, 0, 3, 0, "Built in") })).State);
  }

  [Fact]
  public void APortThatLeadsToManyKindsOfPartsIsNotASlot()
  {
    var devices = new[] { Port(10, 1), Port(11, 0, bus: 1, parent: 10), Port(12, 1, bus: 2, parent: 11), Port(13, 2, bus: 2, parent: 11),
      Card(20, 12, 3, 0, 0, 2, 0, "Contoso Ethernet"), Card(21, 13, 4, 0, 0, 1, 8, "NVMe", "Contoso SSD 1TB") };
    var report = PciSlots.Match(new[] { At("A", SlotUsage.InUse, 0, 1) }, devices);
    Assert.Equal(SlotState.InUse, Only(report).State);
    Assert.Equal(new[] { "Contoso Ethernet", "Contoso SSD 1TB" }, report.Elsewhere.Select(part => part.Name));
  }

  // Memory

  [Fact]
  public void WhatWindowsAndTheFirmwareDisagreeOnIsUnknown()
  {
    var devices = new[] { Port(2, 1), Card(3, 2, 1, 0, 0, 3, 0, "Contoso Graphics") };
    var empty = Only(PciSlots.Match(new[] { At("A", SlotUsage.Empty, 0, 1) }, devices));
    Assert.Equal(SlotState.Unknown, empty.State);
    Assert.Empty(empty.Parts);
    // Said to be in use, with nothing at its address.
    Assert.Equal(SlotState.Unknown, Only(PciSlots.Match(new[] { At("B", SlotUsage.InUse, 9, 0) }, devices)).State);
  }

  [Theory]
  [InlineData(0x1A, 4266, 2133, 2133)]
  [InlineData(0x1A, 3600, 1800, 3600)]
  [InlineData(0x22, 6000, 3000, 6000)]
  [InlineData(0x22, 7200, 3600, 3600)]
  public void AHalfSpeedIsAClockOnlyWhenTooLowToBeReal(int type, int rated, int reported, int running) =>
    Assert.Equal(running, Assert.Single(new Smbios(Table(Stick("DIMM_A1", 8192, rated, reported, type: type))).MemorySlots()).Speed);

  [Fact]
  public void TwoEntriesThatLookAlikeAreBothListed()
  {
    var many = Enumerable.Range(1, 18).Select(number => Running((uint)number, $"tool{number}.exe", 100 * MB))
      .Append(Running(40, "vmmem", GB, 0)).Append(Running(41, "vmmem", GB, 0)).ToArray();
    var items = MemoryItem.From(Made(4 * GB, many));
    Assert.Equal(2, items.Count(item => item.Name == "Virtual machine"));
    Assert.Single(items, item => item.Name == "6 smaller programs");
  }

  [Fact]
  public void WhatOtherProgramsRunIsNotOfferedForClosing() =>
    Assert.Equal(0, Assert.Single(Made(4 * GB, Running(1, "msedgewebview2.exe", GB)).Entries, entry => entry.Name == "msedgewebview2").Closable);

  [Fact]
  public void APartOfWindowsIsNotNamedAfterTheWholeSystem()
  {
    var use = MemoryUse.Of(16 * GB, 16 * GB, 8 * GB, 0, new[] { Running(1, "helper.exe", GB) },
      _ => new ProgramFile(@"C:\Tools\helper.exe", "Microsoft\u00ae Windows\u00ae Operating System", "", "Microsoft Corporation"), @"C:\Windows", session: 1, self: 99);
    Assert.Single(use.Entries, entry => entry.Name == "helper");
  }

  static ProcessMemory Running(uint id, string file, long size, uint session = 1) => new(id, session, file, size);

  static MemoryUse Made(long available, params ProcessMemory[] processes) => MemoryUse.Of(16 * GB, 16 * GB - 200 * MB, available, 700 * MB, processes, FileOf, @"C:\Windows", session: 1, self: 99);

  static ProgramFile? FileOf(ProcessMemory process) => process.File switch
  {
    "browser.exe" => new ProgramFile(@"C:\Program Files\Browser\browser.exe", "Contoso Browser", "Contoso Browser", "Contoso Ltd"),
    "browserhelper.exe" => new ProgramFile(@"C:\Program Files\Browser\browserhelper.exe", "Contoso Browser", "Helper", "Contoso Ltd"),
    "winword.exe" => new ProgramFile(@"C:\Program Files\Office\winword.exe", "Microsoft Office", "Microsoft Word", "Microsoft Corporation"),
    "excel.exe" => new ProgramFile(@"C:\Program Files\Office\excel.exe", "Microsoft Office", "Microsoft Excel", "Microsoft Corporation"),
    "svchost.exe" or "powershell.exe" => new ProgramFile(@"C:\Windows\System32\" + process.File, "Windows", process.File == "powershell.exe" ? "Windows PowerShell" : "Host", "Microsoft Corporation"),
    "Secretary.exe" => new ProgramFile(@"C:\Secretary.exe", "Secretary", "Secretary", "elemosecurity"),
    _ => null,
  };

  static readonly ProcessMemory[] Usual =
  {
    Running(4, "System", 1 * MB, 0), Running(8, "Memory Compression", 300 * MB, 0), Running(20, "svchost.exe", 500 * MB, 0), Running(21, "svchost.exe", 100 * MB),
    Running(30, "browser.exe", 2 * GB), Running(31, "browser.exe", 1 * GB), Running(32, "browserhelper.exe", 200 * MB, 0),
    Running(40, "winword.exe", 300 * MB), Running(41, "excel.exe", 200 * MB), Running(50, "powershell.exe", 90 * MB), Running(60, "odd.exe", 5 * MB), Running(99, "Secretary.exe", 80 * MB),
  };

  [Fact]
  public void EveryByteIsCountedOnce()
  {
    var memory = Made(8 * GB, Usual);
    Assert.Equal(memory.InUse, memory.Entries.Sum(entry => entry.Size));
    Assert.Equal((memory.Usable, memory.Installed), (memory.InUse + memory.Free, memory.Usable + memory.Reserved));
    Assert.Equal((8 * GB, 200 * MB), (memory.Free, memory.Reserved));

    MemoryEntry Named(string name) => Assert.Single(memory.Entries, entry => entry.Name == name);
    Assert.Equal((3 * GB + 200 * MB, 3, 3 * GB), (Named("Contoso Browser").Size, Named("Contoso Browser").Processes, Named("Contoso Browser").Closable));
    Assert.Equal((601 * MB, 3), (Named("Windows").Size, Named("Windows").Processes));
    Assert.Equal(700 * MB, Named("Core and drivers").Size);
    Assert.Equal(300 * MB, Named("Compressed memory").Size);
    Assert.Equal((300 * MB, 200 * MB), (Named("Microsoft Word").Size, Named("Microsoft Excel").Size));
    Assert.Equal((90 * MB, 5 * MB), (Named("Windows PowerShell").Size, Named("odd").Size));
    Assert.Equal(0, Named("Secretary").Closable);
  }

  [Fact]
  public void TotalsReadAMomentApartStillAddUp()
  {
    foreach (long available in new[] { 0, 12 * GB, 15 * GB, 40 * GB })
    {
      var memory = Made(available, Usual);
      Assert.Equal(memory.InUse, memory.Entries.Sum(entry => entry.Size));
      Assert.All(memory.Entries, entry => Assert.True(entry.Size > 0));
      Assert.True(memory.Free >= 0 && memory.Reserved >= 0);
    }
  }

  [Theory]
  [InlineData(8)]
  [InlineData(4)]
  public void TheProcessListIsReadInsideItsBounds(int pointer)
  {
    const long Address = 0x10000;
    int nameAt = 0x100, idAt = pointer == 8 ? 80 : 68, sessionAt = pointer == 8 ? 100 : 80;
    var buffer = new byte[0x400];
    void Put(int at, long value, int size) => Array.Copy(BitConverter.GetBytes(value), 0, buffer, at, size);
    void Process(int at, int next, uint id, long size, string name)
    {
      Put(at, next, 4); Put(at + 8, size, 8); Put(at + 56, name.Length * 2, 2); Put(at + 56 + pointer, Address + at + nameAt, pointer);
      Put(at + idAt, id, 4); Put(at + sessionAt, 1, 4);
      Encoding.Unicode.GetBytes(name).CopyTo(buffer, at + nameAt);
    }
    Process(0, 0x200, 0, 0, "");
    Process(0x200, 0, 77, 5 * MB, "made-up.exe");
    Assert.Equal(new ProcessMemory(77, 1, "made-up.exe", 5 * MB), Assert.Single(MemoryUse.ParseProcesses(buffer, buffer.Length, Address, pointer)));

    // A name that points outside, and a chain that leaves the buffer.
    Put(0x200 + 56 + pointer, Address + buffer.Length - 2, pointer);
    Put(0x200, 0x7FFFFFFF, 4);
    Assert.Equal("Unnamed program", Assert.Single(MemoryUse.ParseProcesses(buffer, buffer.Length, Address, pointer)).File);
    for (int length = 0; length < buffer.Length; length++) Assert.InRange(MemoryUse.ParseProcesses(buffer, length, Address, pointer).Count, 0, 1);
  }

  [Fact]
  public void ADevicePathGetsItsDriveLetter()
  {
    var drives = new[] { ("D:", @"\Device\HarddiskVolume1"), ("C:", @"\Device\HarddiskVolume12") };
    Assert.Equal(@"C:\Windows\a.exe", MemoryUse.LetterPath(@"\Device\HarddiskVolume12\Windows\a.exe", drives));
    Assert.Null(MemoryUse.LetterPath(@"\Device\Mup\server\share\a.exe", drives));
    Assert.Null(MemoryUse.LetterPath("", drives));
  }

  // Suggestions

  static readonly SlotReport NoSlots = new(Array.Empty<SlotContent>(), Array.Empty<PciPart>(), 0);
  static MemorySlot Filled(string name, int speed = 3200, int rated = 3200, bool isSoldered = false) => new(name, false, 8 * GB, "DDR4", speed, rated, "", isSoldered);
  static MemorySlot Free(string name) => new(name, true, null, "", 0, 0, "", false);
  static List<string> Advice(long available, bool isVirtual, params MemorySlot[] sticks) => PcWording.Advice(new PcReport(Made(available, Usual), sticks, NoSlots, isVirtual));

  [Fact]
  public void SuggestionsFollowFromWhatWasMeasured()
  {
    Assert.Equal(new[] { "Memory is fine: 8.00 GB is free. Nothing needs closing.", "If you ever need more, closing Contoso Browser frees about 3.00 GB.", "Memory slot B1 is empty, so memory can be added later." },
      Advice(8 * GB, false, Filled("A1"), Free("B1")));
    Assert.Equal(new[] { "Memory is getting full: 1.00 GB is free.", "Closing Contoso Browser frees about 3.00 GB.", "Every memory slot is taken. More memory means larger sticks.",
      "Memory runs at 2133 MT/s but is made for 3200. The PC's BIOS setup may have a memory profile (XMP or EXPO) for it." }, Advice(1 * GB, false, Filled("A1", 2133), Filled("B1")));
    var machine = Made(1 * GB, Running(1, "browser.exe", 2 * GB), Running(2, "vmmemWSL", 5 * GB, 0));
    Assert.Equal("Shutting down Linux (WSL) frees about 5.00 GB.", PcWording.Advice(new PcReport(machine, Array.Empty<MemorySlot>(), NoSlots, false))[1]);
    // Nothing can be plugged into a virtual machine, or next to memory that is soldered on.
    Assert.Equal(2, Advice(8 * GB, true, Filled("A1", 2133), Free("B1")).Count);
    Assert.Equal(2, Advice(1 * GB, false, Filled("A1", isSoldered: true), Free("B1")).Count);
    Assert.Empty(PcWording.Advice(new PcReport(null, Array.Empty<MemorySlot>(), NoSlots, false)));
  }

  [Fact]
  public void LongListsAreShortenedAndStillAddUp()
  {
    var many = Enumerable.Range(1, 30).Select(number => Running((uint)number * 4, $"tool{number}.exe", number * 10 * MB)).ToArray();
    var items = MemoryItem.From(Made(8 * GB, many));
    Assert.Equal("16 smaller programs", items.Last().Name);
    Assert.Equal(17, items.Count);
    Assert.Equal(new[] { "A1", "6 slots" }, PartItem.From(Enumerable.Range(0, 7).Select(number => number == 0 ? Filled("A1") : Free("S" + number)).ToList()).Select(item => item.Place));
  }

  // Read only, on the PC that runs the tests. The report goes to the named file and nowhere else.
  [Fact]
  public void TheRealPcIsRead()
  {
    if (Environment.GetEnvironmentVariable("SECRETARY_REAL_PC") is not { Length: > 0 } target) return;
    var clock = System.Diagnostics.Stopwatch.StartNew();
    var report = PcReport.Read();
    var lines = new List<string> { $"read in {clock.ElapsedMilliseconds} ms, virtual {report.IsVirtual}", $"{report.Memory! with { Entries = Array.Empty<MemoryEntry>() }}" };
    lines.AddRange(report.Memory.Entries.Select(entry => entry.ToString()));
    lines.AddRange(report.Sticks.Select(stick => stick.ToString()));
    lines.AddRange(report.Slots.Slots.Select(slot => $"{slot.Slot} {slot.State} {string.Join("; ", slot.Parts)}"));
    lines.AddRange(report.Slots.Elsewhere.Select(part => part.ToString()));
    lines.Add($"board parts {report.Slots.BoardParts}");
    lines.AddRange(PciBus.Read().Select(device => $"{device} {string.Join("; ", device.Drives)}"));
    lines.AddRange(PcWording.Advice(report));
    File.WriteAllLines(target, lines);
    Assert.Equal(report.Memory.InUse, report.Memory.Entries.Sum(entry => entry.Size));
  }
}
