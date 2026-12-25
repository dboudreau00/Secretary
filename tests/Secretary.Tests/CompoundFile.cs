using System.IO;
using System.Text;

namespace Secretary.Tests;

// Builds the smallest compound file that holds a summary, the way a Windows Installer package does:
// a header, a table of chains, a directory, and the stream itself, small ones in 64-byte pieces.
static class CompoundFile
{
  const int Sector = 512, Mini = 64, SmallBelow = 4096;
  const uint End = 0xFFFFFFFE, Unused = 0xFFFFFFFF, TableSector = 0xFFFFFFFD;

  public static byte[] Summary(string? subject, string? author, int paddedTo)
  {
    var values = new MemoryStream();
    var places = new List<(uint Id, uint At)>();
    int count = 1 + (subject is null ? 0 : 1) + (author is null ? 0 : 1), valuesAt = 8 + count * 8;

    void Add(uint id, Action<BinaryWriter> write)
    {
      places.Add((id, (uint)(valuesAt + values.Length)));
      var writer = new BinaryWriter(values);
      write(writer);
      writer.Flush();
      while (values.Length % 4 != 0) values.WriteByte(0);
    }
    void AddText(uint id, string? text)
    {
      if (text is null) return;
      byte[] letters = Encoding.GetEncoding(1252).GetBytes(text + "\0");
      Add(id, writer => { writer.Write(30u); writer.Write((uint)letters.Length); writer.Write(letters); });
    }
    Add(1, writer => { writer.Write(2u); writer.Write((ushort)1252); writer.Write((ushort)0); });
    AddText(3, subject);
    AddText(4, author);

    var stream = new MemoryStream();
    var whole = new BinaryWriter(stream);
    whole.Write((ushort)0xFFFE);
    whole.Write((ushort)0);
    whole.Write(0x00020006u);
    whole.Write(new byte[16]);
    whole.Write(1u);
    whole.Write(new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9").ToByteArray());
    whole.Write(48u);
    whole.Write((uint)(valuesAt + values.Length));
    whole.Write((uint)count);
    foreach (var (id, at) in places)
    {
      whole.Write(id);
      whole.Write(at);
    }
    whole.Write(values.ToArray());
    whole.Flush();
    byte[] made = stream.ToArray();
    if (made.Length < paddedTo) Array.Resize(ref made, paddedTo);
    return made;
  }

  public static byte[] Of(byte[] summary)
  {
    bool isSmall = summary.Length < SmallBelow;
    int pieces = (summary.Length + Mini - 1) / Mini;
    int dataSectors = isSmall ? (pieces * Mini + Sector - 1) / Sector : (summary.Length + Sector - 1) / Sector;
    // Sector 0 is the table, 1 the directory, then for a small stream the table of its pieces, then the data.
    int firstData = isSmall ? 3 : 2;
    var file = new byte[Sector * (1 + firstData + dataSectors)];
    void Put(int at, uint value) => Buffer.BlockCopy(BitConverter.GetBytes(value), 0, file, at, 4);
    void Put16(int at, ushort value) => Buffer.BlockCopy(BitConverter.GetBytes(value), 0, file, at, 2);
    int Start(int sector) => Sector * (sector + 1);

    new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(file, 0);
    Put16(24, 0x3E);
    Put16(26, 3);
    Put16(28, 0xFFFE);
    Put16(30, 9);
    Put16(32, 6);
    Put(44, 1);
    Put(48, 1);
    Put(56, SmallBelow);
    Put(60, isSmall ? 2 : End);
    Put(64, isSmall ? 1u : 0u);
    Put(68, End);
    Put(72, 0);
    Put(76, 0);
    for (int slot = 1; slot < 109; slot++) Put(76 + slot * 4, Unused);

    for (int entry = 0; entry < Sector / 4; entry++) Put(Start(0) + entry * 4, Unused);
    Put(Start(0), TableSector);
    Put(Start(0) + 4, End);
    if (isSmall) Put(Start(0) + 8, End);
    for (int sector = 0; sector < dataSectors; sector++)
      Put(Start(0) + (firstData + sector) * 4, sector == dataSectors - 1 ? End : (uint)(firstData + sector + 1));

    void Entry(int number, string name, byte kind, uint child, uint start, uint size)
    {
      int at = Start(1) + number * 128;
      byte[] letters = Encoding.Unicode.GetBytes(name);
      letters.CopyTo(file, at);
      Put16(at + 64, (ushort)(name.Length == 0 ? 0 : letters.Length + 2));
      file[at + 66] = kind;
      Put(at + 68, Unused);
      Put(at + 72, Unused);
      Put(at + 76, child);
      Put(at + 116, start);
      Put(at + 120, size);
    }
    Entry(0, "Root Entry", 5, 1, isSmall ? (uint)firstData : End, isSmall ? (uint)(pieces * Mini) : 0);
    Entry(1, "\u0005SummaryInformation", 2, Unused, isSmall ? 0 : (uint)firstData, (uint)summary.Length);
    Entry(2, "", 0, Unused, 0, 0);
    Entry(3, "", 0, Unused, 0, 0);

    if (isSmall)
    {
      for (int entry = 0; entry < Sector / 4; entry++) Put(Start(2) + entry * 4, Unused);
      for (int piece = 0; piece < pieces; piece++) Put(Start(2) + piece * 4, piece == pieces - 1 ? End : (uint)(piece + 1));
    }
    summary.CopyTo(file, Start(firstData));
    return file;
  }
}
