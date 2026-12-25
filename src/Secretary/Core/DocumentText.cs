using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Secretary.Core;

// The first words of a document, read here on the PC. Best effort: a file that cannot be read gives null.
// The files come from anywhere, so every reader stops early: at a number of bytes, of letters, or of milliseconds.
// A file built to unpack without end, or to keep a pattern search busy, costs a moment and gives nothing.
static class DocumentText
{
  const int PlainLetters = 64 * 1024;

  internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

  static readonly Regex Tags = new(@"<(script|style)\b.*?</\1>|<[^>]*>|&[a-z#0-9]+;", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, Patience);
  static readonly Regex Rtf = new(@"\{\\(fonttbl|colortbl|stylesheet|info|\*)[^{}]*(\{[^{}]*\}[^{}]*)*\}|\\'[0-9a-fA-F]{2}|\\[a-zA-Z]+-?\d* ?|\\.|[{}]", RegexOptions.CultureInvariant, Patience);
  static readonly Regex Spaces = new(@"[\s\p{C}]+", RegexOptions.CultureInvariant, Patience);

  public static string? Read(string path, int limit = 4000)
  {
    try
    {
      string? text = Path.GetExtension(path).ToLowerInvariant() switch
      {
        ".txt" or ".md" or ".markdown" or ".csv" or ".tsv" or ".eml" => Plain(path),
        ".htm" or ".html" => Tags.Replace(Plain(path), " "),
        ".rtf" => Rtf.Replace(Plain(path), ""),
        ".docx" or ".docm" or ".dotx" or ".dotm" => Zipped(path, limit, name => name == "word/document.xml"),
        ".xlsx" or ".xlsm" or ".xltx" => Zipped(path, limit, name => name == "xl/sharedStrings.xml"),
        ".pptx" or ".pptm" or ".ppsx" => Zipped(path, limit, name => name.StartsWith("ppt/slides/slide", StringComparison.Ordinal)),
        ".odt" or ".ods" or ".odp" => Zipped(path, limit, name => name == "content.xml"),
        ".pdf" => PdfText.Read(path, limit),
        _ => null,
      };
      return Tidy(text, limit);
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or XmlException
      or NotSupportedException or RegexMatchTimeoutException)
    {
      return null;
    }
  }

  // One line of plain words, at most the limit long. Null when nothing is left.
  internal static string? Tidy(string? text, int limit)
  {
    if (text is null) return null;
    text = Spaces.Replace(text, " ").Trim();
    return text.Length == 0 ? null : text.Length <= limit ? text : text.Substring(0, limit);
  }

  internal static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

  static string Plain(string path)
  {
    using var stream = Open(path);
    using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
    var text = new char[PlainLetters];
    int length = reader.ReadBlock(text, 0, text.Length);
    return new string(text, 0, length);
  }

  // Word, Excel, PowerPoint and OpenDocument files are zip files of XML. The reader takes the text as it comes
  // and stops at the limit, so however much an entry would unpack to, only the start of it ever is.
  static string Zipped(string path, int limit, Func<string, bool> isWanted)
  {
    var text = new StringBuilder();
    using var stream = Open(path);
    using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
    var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true };
    foreach (var entry in zip.Entries.Where(entry => isWanted(entry.FullName) && entry.FullName.EndsWith(".xml", StringComparison.Ordinal))
      .OrderBy(entry => entry.FullName, StringComparer.Ordinal).Take(3))
    {
      using var content = entry.Open();
      using var reader = XmlReader.Create(content, settings);
      while (text.Length < limit && reader.Read())
        if (reader.NodeType is XmlNodeType.Text or XmlNodeType.SignificantWhitespace) text.Append(reader.Value);
        else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName is "p" or "si" or "h" or "table-cell") text.Append(' ');
    }
    return text.ToString();
  }
}

// Title, subject and the text a PDF draws with plain strings. Fonts with their own letter codes give nothing,
// and neither does a protected file. That is fine: the file name still counts.
static class PdfText
{
  const int FileBytes = 2 * 1024 * 1024, StreamBytes = 512 * 1024, StreamsRead = 60;

  static readonly Encoding Latin = Encoding.GetEncoding(28591);
  const string Literal = @"\((?:\\.|[^\\()])*\)";
  static readonly Regex Described = new(@"/(Title|Subject|Keywords)\s*(" + Literal + @"|<[0-9A-Fa-f\s]*>)", RegexOptions.CultureInvariant, DocumentText.Patience);
  static readonly Regex Shown = new("(" + Literal + @")\s*(?:Tj|'|"")|\[((?:" + Literal + @"|[^\]()])*)\]\s*TJ", RegexOptions.CultureInvariant, DocumentText.Patience);
  static readonly Regex Part = new("(" + Literal + @")|(-?\d+(?:\.\d+)?)", RegexOptions.CultureInvariant, DocumentText.Patience);
  static readonly Regex Escape = new(@"\\([0-7]{1,3}|\r?\n|.)", RegexOptions.CultureInvariant | RegexOptions.Singleline, DocumentText.Patience);
  static readonly Regex NotHex = new("[^0-9A-Fa-f]", RegexOptions.CultureInvariant, DocumentText.Patience);

  public static string? Read(string path, int limit)
  {
    byte[] data;
    using (var stream = DocumentText.Open(path))
    {
      data = new byte[Math.Min(FileBytes, stream.Length)];
      int total = 0, read;
      while (total < data.Length && (read = stream.Read(data, total, data.Length - total)) > 0) total += read;
    }
    string raw = Latin.GetString(data);
    // In a protected file every string and stream is scrambled.
    if (!raw.StartsWith("%PDF", StringComparison.Ordinal) || raw.Contains("/Encrypt")) return null;

    var text = new StringBuilder();
    foreach (Match match in Described.Matches(raw))
      if (Decode(match.Groups[2].Value) is { } described && IsReadable(described)) text.Append(described).Append(". ");

    int position = 0, examined = 0;
    while (text.Length < limit && examined < StreamsRead)
    {
      int start = raw.IndexOf("stream", position, StringComparison.Ordinal);
      int end = start < 0 ? -1 : raw.IndexOf("endstream", start, StringComparison.Ordinal);
      if (end < 0) break;
      position = end + "endstream".Length;

      int owner = raw.LastIndexOf("obj", start, Math.Min(start, 600), StringComparison.Ordinal);
      string about = owner < 0 ? "" : raw.Substring(owner, start - owner);
      if (about.Contains("/Image") || about.Contains("/FontFile") || about.Contains("/XRef") || about.Contains("/ObjStm")) continue;
      int body = start + "stream".Length;
      while (body < end && raw[body] is '\r' or '\n') body++;

      string? content = about.Contains("/FlateDecode") ? Inflate(data, body, end - body) : about.Contains("/Filter") ? null : raw.Substring(body, end - body);
      if (content is null) continue;
      examined++;
      string shown = ShownText(content);
      if (IsReadable(shown)) text.Append(shown).Append(' ');
    }
    return text.ToString();
  }

  static string? Inflate(byte[] data, int offset, int count)
  {
    if (count <= 2) return null;
    try
    {
      // The first two bytes are the zlib header.
      using var packed = new MemoryStream(data, offset + 2, count - 2);
      using var inflater = new DeflateStream(packed, CompressionMode.Decompress);
      var content = new byte[StreamBytes];
      int total = 0, read;
      while (total < content.Length && (read = inflater.Read(content, total, content.Length - total)) > 0) total += read;
      return Latin.GetString(content, 0, total);
    }
    catch (InvalidDataException) { return null; }
  }

  static string ShownText(string content)
  {
    var text = new StringBuilder();
    foreach (Match match in Shown.Matches(content))
    {
      if (match.Groups[1].Success) text.Append(Decode(match.Groups[1].Value));
      else
        foreach (Match part in Part.Matches(match.Groups[2].Value))
          if (part.Groups[1].Success) text.Append(Decode(part.Groups[1].Value));
          // A large step back between two strings is the gap between two words.
          else if (part.Value.Length >= 4 && part.Value[0] == '-') text.Append(' ');
      text.Append(' ');
    }
    return text.ToString();
  }

  static string Decode(string token)
  {
    string text;
    if (token[0] == '<')
    {
      string digits = NotHex.Replace(token, "");
      if (digits.Length % 2 == 1) digits += "0";
      var bytes = new byte[digits.Length / 2];
      for (int index = 0; index < bytes.Length; index++) bytes[index] = Convert.ToByte(digits.Substring(index * 2, 2), 16);
      text = Latin.GetString(bytes);
    }
    else
      text = Escape.Replace(token.Substring(1, token.Length - 2), match =>
      {
        string code = match.Groups[1].Value;
        return code[0] switch
        {
          'n' or 'r' or 't' => " ",
          '\r' or '\n' => "",
          >= '0' and <= '7' => ((char)(Convert.ToInt32(code, 8) & 0xFF)).ToString(),
          _ => code,
        };
      });
    return text.StartsWith("\u00FE\u00FF", StringComparison.Ordinal) ? Encoding.BigEndianUnicode.GetString(Latin.GetBytes(text), 2, text.Length - 2) : text;
  }

  static bool IsReadable(string text)
  {
    if (text.Length < 4) return false;
    int plain = text.Count(letter => letter == ' ' || letter is >= '!' and <= '~' || char.IsLetter(letter));
    int letters = text.Count(char.IsLetter);
    return plain >= text.Length * 0.9 && letters >= text.Length * 0.4;
  }
}
