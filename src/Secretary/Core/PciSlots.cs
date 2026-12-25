namespace Secretary.Core;

// Node and Parent are the numbers Windows gives the device and what it hangs on. Drives are the names of the disks behind it.
sealed record PciDevice(uint Node, uint Parent, PciAddress Address, int Class, int Subclass, string Name, IReadOnlyList<string> Drives)
{
  public bool IsBridge => Class == 6 && Subclass == 4;
}

enum SlotState { Unknown, Empty, Filled, InUse, Unavailable }

sealed record PciPart(string Kind, string Name, int Count = 1);

sealed record SlotContent(ExpansionSlot Slot, SlotState State, IReadOnlyList<PciPart> Parts);

// Elsewhere is what sits in no known slot. BoardParts counts the small parts of the main board nobody plugs in.
sealed record SlotReport(IReadOnlyList<SlotContent> Slots, IReadOnlyList<PciPart> Elsewhere, int BoardParts);

// Puts together what the firmware says about slots and what Windows found on the PCI bus. A device is only placed in a
// slot when both agree on where it is. Any doubt means the slot is shown without a name for what is in it.
static class PciSlots
{
  public static SlotReport Match(IReadOnlyList<ExpansionSlot> slots, IReadOnlyList<PciDevice> devices)
  {
    var children = devices.ToLookup(device => device.Parent);
    var claims = slots.Select(slot => slots.Count(other => other.Address is not null && other.Address == slot.Address) == 1
      ? Behind(slot, devices, children) : new List<PciDevice>()).ToList();
    var disputed = new HashSet<uint>(claims.SelectMany(claim => claim).GroupBy(device => device.Node).Where(same => same.Count() > 1).Select(same => same.Key));

    var placed = new HashSet<uint>();
    var contents = new List<SlotContent>();
    foreach (var (slot, claim) in slots.Zip(claims, (slot, claim) => (slot, claim)))
    {
      bool isSure = claim.Count > 0 && !claim.Any(device => disputed.Contains(device.Node));
      if (isSure) placed.UnionWith(claim.Select(device => device.Node));
      var state = isSure ? SlotState.Filled : slot.Usage switch
      {
        SlotUsage.InUse when slot.Address is null || IsSomethingThere(slot.Address.Value, devices) => SlotState.InUse,
        SlotUsage.Unavailable => SlotState.Unavailable,
        SlotUsage.Empty when claim.Count == 0 && !HoldsUnplaced(slot, devices) => SlotState.Empty,
        _ => SlotState.Unknown,
      };
      contents.Add(new SlotContent(slot, state, isSure ? Parts(claim) : Array.Empty<PciPart>()));
    }

    var rest = devices.Where(device => !placed.Contains(device.Node)).ToList();
    var known = Cards(rest).Where(card => KindOf(card[0]) is not null).ToList();
    return new SlotReport(contents, Merge(known.Select(Part)), rest.Count - known.Sum(card => card.Count));
  }

  static List<PciDevice> Behind(ExpansionSlot slot, IReadOnlyList<PciDevice> devices, ILookup<uint, PciDevice> children)
  {
    var none = new List<PciDevice>();
    // A slot the firmware calls empty cannot be given a name: the two do not agree.
    if (slot.Usage is SlotUsage.Empty or SlotUsage.Unavailable) return none;
    if (slot.Address is not { } address || devices.FirstOrDefault(device => device.Address == address) is not { } found) return none;
    if (!found.IsBridge)
      // What sits on bus 0 is part of the main board or the processor.
      return address.Bus == 0 ? none : devices.Where(device => IsSamePlace(device.Address, address)).ToList();

    // The address is that of the port the slot hangs on.
    var behind = new List<PciDevice>();
    var seen = new HashSet<uint> { found.Node };
    var waiting = new Queue<uint>(seen);
    while (waiting.Count > 0)
      foreach (var child in children[waiting.Dequeue()])
        if (seen.Add(child.Node))
        {
          behind.Add(child);
          waiting.Enqueue(child.Node);
        }
    // A port that leads to different kinds of cards leads to more than this slot.
    var kinds = Cards(behind.Where(device => !device.IsBridge)).Select(card => card[0].Class).Distinct().ToList();
    return kinds.Count == 1 ? behind : none;
  }

  // A port with nothing behind it is an empty one.
  static bool IsSomethingThere(PciAddress address, IReadOnlyList<PciDevice> devices) => devices.Any(device => device.Address == address
    && (!device.IsBridge || devices.Any(child => child.Parent == device.Node)));

  // Windows sees something at the slot's address that is given to no slot.
  static bool HoldsUnplaced(ExpansionSlot slot, IReadOnlyList<PciDevice> devices) => slot.Address is { } address
    && devices.FirstOrDefault(device => device.Address == address) is { } found
    && (found.IsBridge ? devices.Any(device => device.Parent == found.Node) : address.Bus != 0);

  static bool IsSamePlace(PciAddress one, PciAddress other) => one.Bus == other.Bus && one.Device == other.Device;

  // One card can show up as several devices, such as a graphics card and its sound. The one that names the card comes first.
  static IEnumerable<List<PciDevice>> Cards(IEnumerable<PciDevice> devices) => devices
    .GroupBy(device => device.Address.Bus == 0 || device.IsBridge ? (device.Node, 0, 0) : (0u, device.Address.Bus, device.Address.Device))
    .Select(card => card.OrderBy(Rank).ThenBy(device => device.Address.Function).ToList());

  static int Rank(PciDevice device) => device.Class switch { 3 => 0, 2 => 1, 1 => 2, 0x0D => 3, 4 => 4, 0x12 => 5, _ => KindOf(device) is null ? 7 : 6 };

  static IReadOnlyList<PciPart> Parts(IEnumerable<PciDevice> claim) => Merge(Cards(claim.Where(device => !device.IsBridge)).Select(Part));

  static PciPart Part(List<PciDevice> card)
  {
    var main = card[0];
    return new PciPart(KindOf(main) ?? "Card", main.Drives.Count > 0 ? string.Join(", ", main.Drives) : main.Name);
  }

  static IReadOnlyList<PciPart> Merge(IEnumerable<PciPart> parts) =>
    parts.GroupBy(part => (part.Kind, part.Name)).Select(same => same.First() with { Count = same.Count() }).ToList();

  // Null for the small parts of a main board.
  static string? KindOf(PciDevice device) => (device.Class, device.Subclass) switch
  {
    (3, _) => "Graphics",
    (2, _) => "Network",
    (1, 8) => "SSD",
    (1, _) => "Storage",
    (4, _) => "Sound",
    (0x0D, _) => "Wireless",
    (0x12, _) => "Accelerator",
    (0x0C, 3) => "USB",
    _ => null,
  };
}
