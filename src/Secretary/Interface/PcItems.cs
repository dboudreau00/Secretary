using System.Windows.Media;
using Secretary.Core;

namespace Secretary.Interface;

// One line of what uses the memory.
sealed class MemoryItem
{
  const int MostPrograms = 14;

  readonly MemoryKind kind;

  MemoryItem(MemoryKind kind, string name, string note, long size, long whole, int processes)
  {
    this.kind = kind;
    (Name, SizeText, Share) = (name, Wording.Bytes(size), Wording.Percent(size, whole));
    Note = processes < 2 ? note : note.Length == 0 ? $"{processes:N0} processes" : $"{note}, {processes:N0} processes";
  }

  public string Name { get; }
  public string Note { get; }
  public string SizeText { get; }
  public string Share { get; }
  public Brush Brush => BrushOf(kind);
  public string Spoken => $"{Name}, {SizeText}, {Share}{(Note.Length == 0 ? "" : ", " + Note)}";

  public static Brush BrushOf(MemoryKind kind) => Theme.KindBrush(kind switch
  {
    MemoryKind.Program => FileKind.Documents,
    MemoryKind.Windows => FileKind.DiskImages,
    _ => FileKind.Other,
  });

  // The largest programs by name and the rest as one line, so the lines add up to what is in use.
  public static List<MemoryItem> From(MemoryUse memory)
  {
    // Counted by place, not by value: two virtual machines of one size are two entries that look alike.
    int spare = memory.Entries.Count(entry => entry.Kind == MemoryKind.Program) - MostPrograms, programs = 0;
    var small = new List<MemoryEntry>();
    var items = new List<MemoryItem>();
    foreach (var entry in memory.Entries)
      if (entry.Kind == MemoryKind.Program && ++programs > MostPrograms && spare > 1) small.Add(entry);
      else items.Add(new MemoryItem(entry.Kind, entry.Name, entry.Note, entry.Size, memory.InUse, entry.Processes));
    if (small.Count > 0)
      items.Add(new MemoryItem(MemoryKind.Program, $"{small.Count:N0} smaller programs", "", small.Sum(entry => entry.Size), memory.InUse, small.Sum(entry => entry.Processes)));
    return items;
  }
}

// A slot or a part, and what there is to say about it.
sealed record PartItem(string Place, string PlaceNote, string Content, string Note)
{
  const int MostEmpty = 4;

  public static List<PartItem> From(IReadOnlyList<MemorySlot> sticks) =>
    Shorten(sticks, stick => stick.IsEmpty, stick => stick.IsEmpty ? new PartItem(stick.Name, "", "Empty", "") : new PartItem(stick.Name, "",
      string.Join(" ", new[] { stick.Size is { } size ? PcWording.Whole(size) : "Size unknown", stick.Type }.Where(text => text.Length > 0)),
      string.Join(", ", new[] { stick.Speed > 0 ? $"{stick.Speed} MT/s" : "", stick.Maker }.Where(text => text.Length > 0))));

  public static List<PartItem> From(SlotReport report) => Shorten(report.Slots, slot => slot.State == SlotState.Empty, slot => new PartItem(slot.Slot.Name, slot.Slot.Type,
    slot.State switch
    {
      SlotState.Filled => string.Join(", ", slot.Parts.Select(Name)),
      SlotState.Empty => "Empty",
      SlotState.InUse => "In use, contents unknown",
      SlotState.Unavailable => "Cannot be used",
      _ => "Unknown",
    },
    string.Join(", ", slot.Parts.Select(part => part.Kind is "Graphics" or "Network" or "Sound" or "USB" ? part.Kind + " card" : part.Kind).Distinct())));

  public static List<PartItem> Elsewhere(SlotReport report)
  {
    var items = report.Elsewhere.Select(part => new PartItem(part.Kind, "", Name(part), "")).ToList();
    if (report.BoardParts > 0) items.Add(new PartItem("Main board", "", Wording.Count(report.BoardParts, "small part", "small parts"), ""));
    return items;
  }

  static string Name(PciPart part) => (part.Name.Length > 0 ? part.Name : "Unnamed") + (part.Count > 1 ? $" ({part.Count})" : "");

  // A server or a virtual machine can list dozens of empty slots.
  static List<PartItem> Shorten<T>(IReadOnlyList<T> slots, Func<T, bool> isEmpty, Func<T, PartItem> item)
  {
    int empty = slots.Count(isEmpty);
    if (empty <= MostEmpty) return slots.Select(item).ToList();
    return slots.Where(slot => !isEmpty(slot)).Select(item).Append(new PartItem($"{empty:N0} slots", "", "Empty", "")).ToList();
  }
}

static class PcWording
{
  const long GB = 1L << 30;
  // Below this share of free memory, Windows starts moving things out to disk before long.
  const double Tight = 0.2;
  const double WorthClosing = 0.03;

  // Memory is sold in whole gigabytes.
  public static string Whole(long bytes) => bytes >= GB && bytes % GB == 0 ? $"{bytes / GB:N0} GB" : Wording.Bytes(bytes);

  public static string Installed(MemoryUse memory) =>
    memory.Reserved == 0 ? $"{Whole(memory.Installed)} in total" : $"{Whole(memory.Installed)} installed, {Wording.Bytes(memory.Reserved)} set aside for hardware";

  // Only what follows from what was measured. Nothing here is done for the user, and nothing promises more speed.
  public static List<string> Advice(PcReport report)
  {
    var advice = new List<string>();
    bool isTight = false;
    if (report.Memory is { } memory)
    {
      isTight = memory.Free < memory.Usable * Tight;
      advice.Add(isTight ? $"Memory is getting full: {Wording.Bytes(memory.Free)} is free." : $"Memory is fine: {Wording.Bytes(memory.Free)} is free. Nothing needs closing.");
      var largest = memory.Entries.Where(entry => entry.Kind == MemoryKind.Program).OrderByDescending(entry => entry.Closable).FirstOrDefault();
      if (largest is not null && largest.Closable >= memory.Usable * WorthClosing)
      {
        string action = !largest.IsMachine ? $"closing {largest.Name}" : largest.Name == "Virtual machine" ? "shutting down the virtual machine" : $"shutting down {largest.Name}";
        advice.Add($"{(isTight ? char.ToUpperInvariant(action[0]) + action.Substring(1) : "If you ever need more, " + action)} frees about {Wording.Bytes(largest.Closable)}.");
      }
    }
    if (report.IsVirtual) return advice;

    var filled = report.Sticks.Where(stick => !stick.IsEmpty).ToList();
    var empty = report.Sticks.Where(stick => stick.IsEmpty).ToList();
    if (filled.Count > 0 && !filled.Any(stick => stick.IsSoldered))
    {
      if (empty.Count > 0)
        advice.Add($"{(empty.Count == 1 ? $"Memory slot {empty[0].Name} is" : $"{empty.Count:N0} memory slots are")} empty, so {(isTight ? "adding a stick would give this PC more room" : "memory can be added later")}.");
      else if (isTight) advice.Add("Every memory slot is taken. More memory means larger sticks.");
    }
    if (filled.Where(stick => stick.Speed > 0 && stick.RatedSpeed - stick.Speed > stick.RatedSpeed / 50).OrderBy(stick => stick.Speed).FirstOrDefault() is { } slow)
      advice.Add($"Memory runs at {slow.Speed} MT/s but is made for {slow.RatedSpeed}. {(slow.IsSoldered ? "The PC may not support more." : "The PC's BIOS setup may have a memory profile (XMP or EXPO) for it.")}");
    return advice;
  }
}
