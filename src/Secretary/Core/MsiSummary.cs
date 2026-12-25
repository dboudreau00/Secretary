using System.IO;
using System.Text;

namespace Secretary.Core;

// The product and maker a Windows Installer package names in its summary. A package is a compound file: a small
// file system inside one file. It is read here step by step, every position is checked against the file, and
// every walk through it has a longest length, so a damaged or hostile package gives nothing and costs little.
// Nothing in the package is run, and Windows Installer is not asked to open it.
static class MsiSummary
{
  const int HeaderLength = 512, EntryLength = 128, MiniLength = 64, FirstTableSlots = 109;
  const int MostSectors = 1 << 16, LongestDirectory = 4 * 1024 * 1024, LongestSummary = 64 * 1024, LongestText = 200, MostProperties = 64;
  // From here up a number marks the end of a chain or an unused place. It is not a sector.
  const uint FirstMarker = 0xFFFFFFFA;
  const string SummaryName = "\u0005SummaryInformation";
  const uint CodePageId = 1, SubjectId = 3, AuthorId = 4, ShortType = 2, TextType = 30;
  const byte StreamKind = 2;

  static readonly byte[] Signature = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };

  // Null for a file that is not a readable package. Either name can be missing.
  public static (string? Product, string? Maker)? Read(string path)
  {
    try
    {
      using var file = DocumentText.Open(path);
      return Parse(new Reader(file).Summary());
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
  }

  static ushort U16(byte[] data, long at) => at < 0 || at + 2 > data.Length ? throw new InvalidDataException() : BitConverter.ToUInt16(data, (int)at);

  static uint U32(byte[] data, long at) => at < 0 || at + 4 > data.Length ? throw new InvalidDataException() : BitConverter.ToUInt32(data, (int)at);

  sealed class Reader
  {
    readonly Stream file;
    readonly byte[] header;
    readonly int sectorLength;
    readonly List<uint> tableSectors = new();
    byte[]? tablePage;
    int tablePageNumber = -1;

    public Reader(Stream file)
    {
      this.file = file;
      header = ReadAt(0, HeaderLength);
      int shift = U16(header, 30);
      if (!header.Take(Signature.Length).SequenceEqual(Signature) || shift is not (9 or 12) || U16(header, 32) != 6) throw new InvalidDataException();
      sectorLength = 1 << shift;

      // Where the table of chains is kept: the first places are in the header, the rest in a chain of their own.
      for (int slot = 0; slot < FirstTableSlots; slot++) AddTableSector(U32(header, 76 + slot * 4));
      uint more = U32(header, 68);
      for (int steps = 0; more < FirstMarker && steps < MostSectors; steps++)
      {
        byte[] page = Sector(more);
        for (int at = 0; at < sectorLength - 4; at += 4) AddTableSector(U32(page, at));
        more = U32(page, sectorLength - 4);
      }
    }

    void AddTableSector(uint sector)
    {
      if (sector < FirstMarker) tableSectors.Add(sector);
    }

    byte[] ReadAt(long position, int count)
    {
      if (position < 0 || position + count > file.Length) throw new InvalidDataException();
      var data = new byte[count];
      file.Position = position;
      int total = 0, read;
      while (total < count && (read = file.Read(data, total, count - total)) > 0) total += read;
      return total == count ? data : throw new InvalidDataException();
    }

    byte[] Sector(uint number) => ReadAt((number + 1L) * sectorLength, sectorLength);

    uint After(uint sector)
    {
      int perPage = sectorLength / 4, page = (int)(sector / perPage);
      if (page >= tableSectors.Count) throw new InvalidDataException();
      if (page != tablePageNumber) (tablePage, tablePageNumber) = (Sector(tableSectors[page]), page);
      return U32(tablePage!, sector % perPage * 4);
    }

    // The sectors of one chain in order, at most so many. A chain that loops ends at that number too.
    List<uint> Chain(uint first, int most)
    {
      var sectors = new List<uint>();
      for (uint sector = first; sector < FirstMarker && sectors.Count < most; sector = After(sector)) sectors.Add(sector);
      return sectors;
    }

    byte[] Join(List<uint> sectors, int length)
    {
      var data = new byte[length];
      for (int filled = 0, index = 0; filled < length; filled += sectorLength, index++)
      {
        if (index >= sectors.Count) throw new InvalidDataException();
        Buffer.BlockCopy(Sector(sectors[index]), 0, data, filled, Math.Min(sectorLength, length - filled));
      }
      return data;
    }

    public byte[] Summary()
    {
      var directorySectors = Chain(U32(header, 48), LongestDirectory / sectorLength);
      byte[] directory = Join(directorySectors, directorySectors.Count * sectorLength);
      int entries = directory.Length / EntryLength;
      if (entries == 0) throw new InvalidDataException();

      // The streams at the top of the package hang in a tree below the first entry. One of them is the summary.
      var pending = new Stack<uint>();
      var seen = new HashSet<uint>();
      pending.Push(U32(directory, 76));
      while (pending.Count > 0)
      {
        uint number = pending.Pop();
        if (number >= entries || !seen.Add(number)) continue;
        long entry = (long)number * EntryLength;
        pending.Push(U32(directory, entry + 68));
        pending.Push(U32(directory, entry + 72));

        int nameBytes = U16(directory, entry + 64);
        if (directory[entry + 66] != StreamKind || nameBytes != (SummaryName.Length + 1) * 2) continue;
        if (Encoding.Unicode.GetString(directory, (int)entry, nameBytes - 2) != SummaryName) continue;

        uint first = U32(directory, entry + 116);
        int length = (int)Math.Min(U32(directory, entry + 120), LongestSummary);
        return U32(directory, entry + 120) >= U32(header, 56)
          ? Join(Chain(first, (length + sectorLength - 1) / sectorLength), length)
          : Small(first, length, U32(directory, 116));
      }
      throw new InvalidDataException();
    }

    // A small stream lies in 64-byte pieces inside the first entry's own stream, with a table of chains of its own.
    byte[] Small(uint first, int length, uint holderStart)
    {
      var holder = Chain(holderStart, MostSectors);
      var table = Chain(U32(header, 60), MostSectors);
      int perPage = sectorLength / 4;
      var data = new byte[length];
      uint piece = first;
      for (int filled = 0; filled < length; filled += MiniLength)
      {
        long at = (long)piece * MiniLength;
        if (piece >= FirstMarker || at / sectorLength >= holder.Count || piece / perPage >= table.Count) throw new InvalidDataException();
        Buffer.BlockCopy(Sector(holder[(int)(at / sectorLength)]), (int)(at % sectorLength), data, filled, Math.Min(MiniLength, length - filled));
        piece = U32(Sector(table[(int)(piece / perPage)]), piece % perPage * 4);
      }
      return data;
    }
  }

  // The summary is a list of numbered properties. Number 3 is the subject, which names the product, and
  // number 4 the author, which names who made it.
  static (string? Product, string? Maker) Parse(byte[] data)
  {
    if (U16(data, 0) != 0xFFFE || U32(data, 24) < 1) throw new InvalidDataException();
    long section = U32(data, 44);
    long count = Math.Min(U32(data, section + 4), MostProperties);
    var places = new Dictionary<uint, long>();
    for (int index = 0; index < count; index++) places[U32(data, section + 8 + index * 8L)] = section + U32(data, section + 12 + index * 8L);

    var encoding = Encoding.GetEncoding(1252);
    if (places.TryGetValue(CodePageId, out long page) && U32(data, page) == ShortType)
      try { encoding = Encoding.GetEncoding(U16(data, page + 4)); }
      catch (Exception error) when (error is ArgumentException or NotSupportedException) { }

    string? Text(uint id)
    {
      if (!places.TryGetValue(id, out long at) || U32(data, at) != TextType) return null;
      long length = U32(data, at + 4);
      if (length > 1024 || at + 8 + length > data.Length) return null;
      return DocumentText.Tidy(encoding.GetString(data, (int)at + 8, (int)length), LongestText);
    }
    return (Text(SubjectId), Text(AuthorId));
  }
}
