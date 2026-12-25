using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Secretary.Core;

enum Provider { Off, Claude, OpenAI, Gemini, Grok, Custom }

// Claude speaks its own protocol. The others, and most local servers, accept the chat completions one.
sealed record ProviderInfo(Provider Id, string Name, string Address, string Model, bool IsMessages = false);

static class Providers
{
  public static readonly IReadOnlyList<ProviderInfo> All = new[]
  {
    new ProviderInfo(Provider.Off, "Off", "", ""),
    new ProviderInfo(Provider.Claude, "Claude", "https://api.anthropic.com/v1/messages", "claude-opus-5-6", IsMessages: true),
    new ProviderInfo(Provider.OpenAI, "OpenAI", "https://api.openai.com/v1/chat/completions", "gpt-6.2-sol"),
    new ProviderInfo(Provider.Gemini, "Gemini", "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions", "gemini-3.8-flash"),
    new ProviderInfo(Provider.Grok, "Grok", "https://api.x.ai/v1/chat/completions", "grok-4.7"),
    new ProviderInfo(Provider.Custom, "Custom", "http://localhost:11434/v1", ""),
  };

  public static ProviderInfo Of(Provider provider) => All[(int)provider];
}

sealed class AssistantSettings
{
  readonly Dictionary<Provider, string> models = new();

  public Provider Provider { get; set; }
  public string Address { get; set; } = Providers.Of(Provider.Custom).Address;
  public bool SendsText { get; set; }
  public bool SuggestsNames { get; set; } = true;
  public HashSet<Provider> SavedKeys { get; } = new();

  public ProviderInfo Info => Providers.Of(Provider);
  public bool IsOn => Provider != Provider.Off;
  public bool HasKey => SavedKeys.Contains(Provider);
  // A server on this PC needs no key. Every other provider does.
  public bool IsReady => IsOn && Model.Length > 0 && (HasKey || Provider == Provider.Custom);

  public string Model
  {
    get => ModelOf(Provider);
    set => models[Provider] = value.Trim();
  }

  public string ModelOf(Provider provider) => models.TryGetValue(provider, out string? model) && model.Length > 0 ? model : Providers.Of(provider).Model;

  internal void SetModel(Provider provider, string model) => models[provider] = model;
}

// The assistant's settings, in the signed-in user's own AppData. A key is stored encrypted for that user by
// Windows (DPAPI), is never shown again, and is sent only to the provider it was saved for.
sealed class AssistantStore
{
  static readonly byte[] Purpose = Encoding.UTF8.GetBytes("Secretary assistant key");

  readonly string file;

  public AssistantStore(string folder) => file = Path.Combine(folder, "Assistant.txt");

  public AssistantSettings Load()
  {
    var settings = new AssistantSettings();
    foreach (var pair in ReadLines())
    {
      string[] name = pair.Key.Split('.');
      Provider about = Provider.Off;
      if (name.Length == 2 && !Enum.TryParse(name[1], out about)) continue;
      switch (name[0])
      {
        case "provider" when Enum.TryParse(pair.Value, out Provider chosen) && Enum.IsDefined(typeof(Provider), chosen): settings.Provider = chosen; break;
        case "address": settings.Address = pair.Value; break;
        case "text": settings.SendsText = pair.Value == "yes"; break;
        case "names": settings.SuggestsNames = pair.Value == "yes"; break;
        case "model" when name.Length == 2: settings.SetModel(about, pair.Value); break;
        case "key" when name.Length == 2: settings.SavedKeys.Add(about); break;
      }
    }
    return settings;
  }

  public void Save(AssistantSettings settings)
  {
    var lines = ReadLines();
    lines["provider"] = settings.Provider.ToString();
    lines["address"] = settings.Address.Trim();
    lines["text"] = settings.SendsText ? "yes" : "no";
    lines["names"] = settings.SuggestsNames ? "yes" : "no";
    foreach (var info in Providers.All.Skip(1)) lines["model." + info.Id] = settings.ModelOf(info.Id);
    Write(lines);
  }

  // A key is one run of plain letters, digits and signs. Anything else was pasted by mistake, and a line break
  // in it would add lines of its own to a request.
  public static bool IsKey(string? key) => key is { Length: > 0 and <= 400 } && key.All(letter => letter is > ' ' and <= '~');

  public void SaveKey(Provider provider, string key)
  {
    if (!IsKey(key.Trim())) throw new ArgumentException("Not a key.", nameof(key));
    var lines = ReadLines();
    lines["key." + provider] = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), Purpose, DataProtectionScope.CurrentUser));
    Write(lines);
  }

  public void ForgetKey(Provider provider)
  {
    var lines = ReadLines();
    if (lines.Remove("key." + provider)) Write(lines);
  }

  // Null when no key is saved, or when it was saved by another user or on another PC.
  public string? ReadKey(Provider provider)
  {
    if (!ReadLines().TryGetValue("key." + provider, out string? stored)) return null;
    try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), Purpose, DataProtectionScope.CurrentUser)); }
    catch (Exception error) when (error is CryptographicException or FormatException) { return null; }
  }

  SortedDictionary<string, string> ReadLines()
  {
    var lines = new SortedDictionary<string, string>(StringComparer.Ordinal);
    if (!File.Exists(file)) return lines;
    foreach (string line in File.ReadAllLines(file))
    {
      int tab = line.IndexOf('\t');
      if (tab > 0) lines[line.Substring(0, tab)] = line.Substring(tab + 1);
    }
    return lines;
  }

  void Write(SortedDictionary<string, string> lines)
  {
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllLines(file, lines.Select(pair => pair.Key + "\t" + pair.Value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')));
  }
}
