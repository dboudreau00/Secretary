using System.Text;

namespace Secretary.Core;

// Every device on the PCI bus as Windows knows it. Reads names and places only.
static class PciBus
{
  const uint TypeNumber = 7, TypeByte = 3, TypeText = 0x12;
  const string Device = "a45c254e-df1c-4efd-8020-67d146a850e0", Pci = "3ab22e31-8264-4b4e-9af5-a8d2d8e33e62";
  const int MostChildren = 64;

  static PcNative.PropertyKey description = new(Device, 2), className = new(Device, 9), friendlyName = new(Device, 14),
    busNumber = new(Device, 23), place = new(Device, 30), baseClass = new(Pci, 3), subclass = new(Pci, 4);

  public static List<PciDevice> Read()
  {
    var found = new List<PciDevice>();
    if (PcNative.GetDeviceListSize(out int length, "PCI", PcNative.PresentFromEnumerator) != 0 || length <= 0) return found;
    var list = new char[length];
    if (PcNative.GetDeviceList("PCI", list, length, PcNative.PresentFromEnumerator) != 0) return found;
    foreach (string id in new string(list).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
    {
      if (PcNative.LocateDevice(out uint node, id, 0) != 0) continue;
      if (Number(node, ref busNumber) is not { } bus || Number(node, ref place) is not { } spot) continue;
      if (PcNative.GetParent(out uint parent, node, 0) != 0) parent = 0;
      int kind = Number(node, ref baseClass) ?? 0;
      found.Add(new PciDevice(node, parent, new PciAddress(bus, spot >> 16, spot & 0xFFFF), kind, Number(node, ref subclass) ?? 0, NameOf(node), kind == 1 ? Drives(node) : Array.Empty<string>()));
    }
    return found;
  }

  static string NameOf(uint node)
  {
    string name = Text(node, ref friendlyName);
    if (name.Length == 0) name = Text(node, ref description);
    return Smbios.Readable(name.Replace("(R)", " ").Replace("(TM)", " "));
  }

  static IReadOnlyList<string> Drives(uint controller)
  {
    var drives = new List<string>();
    int count = 0;
    for (int result = PcNative.GetChild(out uint child, controller, 0); result == 0 && count < MostChildren; result = PcNative.GetSibling(out child, child, 0), count++)
      if (Text(child, ref className) == "DiskDrive" && NameOf(child) is { Length: > 0 } name) drives.Add(name);
    return drives;
  }

  static int? Number(uint node, ref PcNative.PropertyKey key)
  {
    var value = new byte[4];
    int size = value.Length;
    return PcNative.GetDeviceProperty(node, ref key, out uint type, value, ref size, 0) == 0 && type is TypeNumber or TypeByte ? BitConverter.ToInt32(value, 0) : null;
  }

  static string Text(uint node, ref PcNative.PropertyKey key)
  {
    var value = new byte[1024];
    int size = value.Length;
    return PcNative.GetDeviceProperty(node, ref key, out uint type, value, ref size, 0) == 0 && type == TypeText && size >= 0 && size <= value.Length
      ? Smbios.Readable(Encoding.Unicode.GetString(value, 0, size)) : "";
  }
}
