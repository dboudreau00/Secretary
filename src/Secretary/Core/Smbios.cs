using System.Globalization;
using System.Text;

namespace Secretary.Core;

// Size is null when the firmware does not know it. Speeds are in MT/s, 0 when not reported.
sealed record MemorySlot(string Name, bool IsEmpty, long? Size, string Type, int Speed, int RatedSpeed, string Maker, bool IsSoldered);

enum SlotUsage { Unknown, Empty, InUse, Unavailable }

// Where the slot sits on the PCI bus, when the firmware says so.
readonly record struct PciAddress(int Bus, int Device, int Function);

sealed record ExpansionSlot(string Name, string Type, SlotUsage Usage, PciAddress? Address);

// The hardware list the PC's firmware keeps (SMBIOS). It is often incomplete and may be plain wrong, so every length
// is checked against the bytes that are there. Serial numbers are never read out of it.
sealed class Smbios
{
  const int HeaderLength = 8, LongestText = 64;
  const byte SystemType = 1, SlotType = 9, MemoryArrayType = 16, MemoryDeviceType = 17, EndType = 127;
  const byte SystemMemoryUse = 3;
  const long KB = 1L << 10, MB = 1L << 20, LargestStick = 4L << 40;

  static readonly HashSet<string> Placeholders = new(StringComparer.OrdinalIgnoreCase)
  {
    "to be filled by o.e.m.", "to be filled by oem", "default string", "unknown", "undefined", "not specified", "not available", "none",
    "n/a", "empty", "[empty]", "no dimm", "no module installed", "null", "other", "oem",
  };

  // Makers that some firmware gives as the number the memory industry assigned to them.
  static readonly Dictionary<string, string> MakerCodes = new(StringComparer.OrdinalIgnoreCase)
  {
    ["80CE"] = "Samsung", ["80AD"] = "SK hynix", ["802C"] = "Micron", ["0198"] = "Kingston",
    ["029E"] = "Corsair", ["04CD"] = "G.Skill", ["04CB"] = "ADATA", ["859B"] = "Crucial",
  };

  readonly List<Entry> entries = new();

  public static Smbios Read()
  {
    uint size = PcNative.GetSystemFirmwareTable(PcNative.RawSmbios, 0, null, 0);
    if (size is 0 or > 16 * 1024 * 1024) return new Smbios(Array.Empty<byte>());
    var table = new byte[size];
    uint filled = PcNative.GetSystemFirmwareTable(PcNative.RawSmbios, 0, table, size);
    return new Smbios(filled == 0 || filled > size ? Array.Empty<byte>() : table);
  }

  // The bytes GetSystemFirmwareTable gives: 8 bytes ending in the length, then the entries.
  public Smbios(byte[] table)
  {
    if (table.Length < HeaderLength) return;
    int end = (int)Math.Min(table.Length, HeaderLength + (long)BitConverter.ToUInt32(table, 4));
    int at = HeaderLength;
    while (at + 4 <= end)
    {
      int length = table[at + 1];
      if (length < 4 || at + length > end || table[at] == EndType) return;
      var entry = new Entry(table, at, length);
      at += length;
      while (at < end && table[at] != 0)
      {
        int stop = Array.IndexOf(table, (byte)0, at, end - at);
        if (stop < 0) stop = end;
        entry.Texts.Add(Readable(Encoding.UTF8.GetString(table, at, stop - at)));
        at = stop + 1;
      }
      entries.Add(entry);
      // An entry ends with an empty text, and one without texts ends with two zeros.
      at += entry.Texts.Count == 0 ? 2 : 1;
    }
  }

  sealed class Entry
  {
    readonly byte[] table;
    readonly int start, length;
    public Entry(byte[] table, int start, int length) => (this.table, this.start, this.length) = (table, start, length);

    public List<string> Texts { get; } = new();
    public byte Type => table[start];

    // Older firmware has shorter entries. A field that is not there reads as 0.
    public int Byte(int offset) => offset < length ? table[start + offset] : 0;
    public int Word(int offset) => offset + 2 <= length ? BitConverter.ToUInt16(table, start + offset) : 0;
    public uint Long(int offset) => offset + 4 <= length ? BitConverter.ToUInt32(table, start + offset) : 0;
    public bool Has(int offset) => offset < length;

    public string Text(int offset)
    {
      int number = Byte(offset);
      string text = number > 0 && number <= Texts.Count ? Texts[number - 1] : "";
      return Placeholders.Contains(text) ? "" : text;
    }
  }

  // A name from firmware or a file, safe to put on the screen: one line, no hidden characters, not endless.
  public static string Readable(string? text)
  {
    if (string.IsNullOrWhiteSpace(text)) return "";
    var kept = text!.Select(letter => char.IsWhiteSpace(letter) ? ' ' : letter).Where(letter => !char.IsControl(letter) && letter != '\uFFFD'
      && char.GetUnicodeCategory(letter) is not (UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned));
    string clean = string.Join(" ", new string(kept.ToArray()).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
    return clean.Length <= LongestText ? clean : clean.Substring(0, LongestText).TrimEnd();
  }

  // A virtual machine's slots are made up, so nothing can be plugged into them.
  public bool IsVirtual => entries.Any(entry => entry.Type == SystemType && new[] { "vmware", "virtual", "qemu", "innotek", "xen", "kvm", "parallels" }
    .Any(word => $"{entry.Text(4)} {entry.Text(5)}".IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0));

  public List<MemorySlot> MemorySlots()
  {
    // Some boards also list the chip that holds the firmware. Only what serves as main memory counts.
    var others = new HashSet<int>(entries.Where(entry => entry.Type == MemoryArrayType && entry.Has(5) && entry.Byte(5) != SystemMemoryUse).Select(entry => entry.Word(2)));
    var devices = entries.Where(entry => entry.Type == MemoryDeviceType && entry.Has(0x0D) && !others.Contains(entry.Word(4))).ToList();
    var names = devices.Select(device => device.Text(0x10)).ToList();
    return devices.Select((device, index) =>
    {
      string name = names[index], bank = device.Text(0x11);
      if (name.Length == 0) name = $"Slot {index + 1}";
      else if (names.Count(other => other == name) > 1) name = bank.Length > 0 ? $"{name}, {bank}" : $"{name}, slot {index + 1}";
      if (device.Word(0x0C) == 0) return new MemorySlot(name, true, null, "", 0, 0, "", false);

      int rated = Speed(device, 0x15, 0x54), running = Speed(device, 0x20, 0x58);
      string type = MemoryType(device.Byte(0x12));
      // Some firmware gives the clock of the running speed, which is half of it. A kit can also really run at
      // half its speed, so this only holds below what that kind of memory is normally run at.
      int lowest = type switch { "DDR3" => 1066, "DDR4" => 2133, "DDR5" => 3200, _ => int.MaxValue };
      if (running > 0 && running < lowest && Math.Abs(running * 2 - rated) <= rated / 50) running = rated;
      return new MemorySlot(name, false, SizeOf(device), type, running > 0 ? running : rated, rated, Maker(device.Text(0x17)),
        type.StartsWith("LP", StringComparison.Ordinal) || device.Byte(0x0E) is 0x0B or 0x10);
    }).ToList();
  }

  static long? SizeOf(Entry device)
  {
    int size = device.Word(0x0C);
    if (size == 0xFFFF) return null;
    long bytes = size == 0x7FFF && device.Has(0x1F) ? (device.Long(0x1C) & 0x7FFFFFFF) * MB
      : (size & 0x8000) != 0 ? (size & 0x7FFF) * KB : size * MB;
    return bytes is > 0 and <= LargestStick ? bytes : null;
  }

  static int Speed(Entry device, int offset, int longOffset)
  {
    long speed = device.Word(offset) == 0xFFFF ? device.Long(longOffset) & 0x7FFFFFFF : device.Word(offset);
    return speed is >= 100 and <= 100_000 ? (int)speed : 0;
  }

  static string MemoryType(int code) => code switch
  {
    0x12 => "DDR", 0x13 or 0x14 => "DDR2", 0x18 => "DDR3", 0x1A => "DDR4", 0x22 => "DDR5",
    0x1B => "LPDDR", 0x1C => "LPDDR2", 0x1D => "LPDDR3", 0x1E => "LPDDR4", 0x23 => "LPDDR5", _ => "",
  };

  static string Maker(string text)
  {
    string code = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text.Substring(2) : text;
    bool isCode = code.Length >= 4 && code.All(Uri.IsHexDigit) && code.Any(char.IsDigit);
    return !isCode ? text : MakerCodes.TryGetValue(code.Substring(0, 4), out string maker) ? maker : "";
  }

  public List<ExpansionSlot> ExpansionSlots() => entries.Where(entry => entry.Type == SlotType && entry.Has(7)).Select((slot, index) =>
  {
    string name = slot.Text(4);
    var usage = slot.Byte(7) switch { 3 => SlotUsage.Empty, 4 => SlotUsage.InUse, 5 => SlotUsage.Unavailable, _ => SlotUsage.Unknown };
    int segment = slot.Word(0x0D), bus = slot.Byte(0x0F), place = slot.Byte(0x10);
    bool isPlaced = slot.Has(0x10) && segment == 0 && bus != 0xFF && place != 0xFF;
    return new ExpansionSlot(name.Length > 0 ? name : $"Slot {index + 1}", SlotKind(slot.Byte(5), slot.Byte(6)), usage,
      isPlaced ? new PciAddress(bus, place >> 3, place & 7) : null);
  }).ToList();

  static string SlotKind(int type, int width)
  {
    string lanes = width switch { 8 => " x1", 9 => " x2", 0x0A => " x4", 0x0B => " x8", 0x0C => " x12", 0x0D => " x16", 0x0E => " x32", _ => "" };
    return type switch
    {
      0x14 or 0x15 or 0x16 or 0x17 => "M.2",
      0x06 or 0x0E or 0x12 => "PCI",
      0x0F or 0x10 or 0x11 or 0x13 => "AGP",
      0xA6 or 0xAC or 0xB2 or 0xB9 or 0xBF => "PCIe x1",
      0xA7 or 0xAD or 0xB3 or 0xBA or 0xC0 => "PCIe x2",
      0xA8 or 0xAE or 0xB4 or 0xBB or 0xC1 => "PCIe x4",
      0xA9 or 0xAF or 0xB5 or 0xBC or 0xC2 => "PCIe x8",
      0xAA or 0xB0 or 0xB6 or 0xBD or 0xC3 => "PCIe x16",
      0xA5 or 0xAB or 0xB1 or 0xB8 or 0xBE or 0xC4 => "PCIe" + lanes,
      _ => "",
    };
  }
}
