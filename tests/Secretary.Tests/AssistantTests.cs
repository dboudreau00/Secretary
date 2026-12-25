using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using Secretary.Core;

namespace Secretary.Tests;

// No test goes online: the provider is a stand-in that records what it was sent.
sealed class StandInProvider : HttpMessageHandler
{
  public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
  public string Answer { get; set; } = "{}";
  public List<(Uri Address, Dictionary<string, string> Headers, string Body)> Requests { get; } = new();

  protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
  {
    var headers = request.Headers.ToDictionary(header => header.Key, header => string.Join(",", header.Value), StringComparer.OrdinalIgnoreCase);
    Requests.Add((request.RequestUri!, headers, await request.Content!.ReadAsStringAsync()));
    return new HttpResponseMessage(Status) { Content = new StringContent(Answer, Encoding.UTF8, "application/json") };
  }
}

public class AssistantTests : IDisposable
{
  const string MadeUpKey = "test-key-0123456789";

  readonly Sandbox sandbox = new();
  readonly StandInProvider provider = new();
  public void Dispose() => sandbox.Dispose();

  static AssistantSettings Settings(Provider provider, string? address = null)
  {
    var settings = new AssistantSettings { Provider = provider };
    if (address is not null) settings.Address = address;
    return settings;
  }

  Task<string> Ask(AssistantSettings settings, string? key = MadeUpKey)
  {
    var client = new AssistantClient(provider);
    return client.AskAsync(settings, key, "instructions", "question", CancellationToken.None);
  }

  List<Suggestion> Rows(params string[] names) => names.Select(name =>
    new Suggestion(new FilingFile(sandbox.PathOf(@"Documents\PDFs\" + name), sandbox.PathOf(@"Documents\PDFs"), false, 10, 10, "secret words inside", null))).ToList();

  // The client

  [Fact]
  public async Task ClaudeIsAskedThroughItsMessagesProtocol()
  {
    provider.Answer = """{"content":[{"type":"thinking","thinking":""},{"type":"text","text":"[1]"},{"type":"text","text":"[2]"}],"stop_reason":"end_turn"}""";
    Assert.Equal("[1][2]", await Ask(Settings(Provider.Claude)));

    var (address, headers, body) = Assert.Single(provider.Requests);
    Assert.Equal("https://api.anthropic.com/v1/messages", address.ToString());
    Assert.Equal(MadeUpKey, headers["x-api-key"]);
    Assert.Equal("2026-10-21", headers["anthropic-version"]);
    Assert.False(headers.ContainsKey("Authorization"));
    Assert.False(headers.ContainsKey("Expect"));
    Assert.Contains("\"model\":\"claude-opus-5-6\"", body);
    Assert.Contains("\"system\":\"instructions\"", body);
    Assert.Contains("\"fallbacks\":\"default\"", body);
    Assert.Contains("\"effort\":\"low\"", body);
    Assert.DoesNotContain(MadeUpKey, body);
  }

  [Fact]
  public async Task AnOlderClaudeModelGetsNoOptionsItWouldRefuse()
  {
    provider.Answer = """{"content":[{"type":"text","text":"ok"}]}""";
    var settings = Settings(Provider.Claude);
    settings.Model = "claude-haiku-4-5";
    await Ask(settings);
    Assert.DoesNotContain("fallbacks", provider.Requests[0].Body);
    Assert.DoesNotContain("output_config", provider.Requests[0].Body);
    Assert.False(provider.Requests[0].Headers.ContainsKey("anthropic-beta"));
  }

  [Theory]
  [InlineData("OpenAI", "https://api.openai.com/v1/chat/completions")]
  [InlineData("Gemini", "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions")]
  [InlineData("Grok", "https://api.x.ai/v1/chat/completions")]
  public async Task TheOthersAreAskedThroughChatCompletions(string name, string expected)
  {
    var chosen = (Provider)Enum.Parse(typeof(Provider), name);
    provider.Answer = """{"choices":[{"message":{"role":"assistant","content":"[3]"},"finish_reason":"stop"}]}""";
    Assert.Equal("[3]", await Ask(Settings(chosen)));

    var (address, headers, body) = Assert.Single(provider.Requests);
    Assert.Equal(expected, address.ToString());
    Assert.Equal("Bearer " + MadeUpKey, headers["Authorization"]);
    Assert.False(headers.ContainsKey("x-api-key"));
    Assert.Contains("\"role\":\"system\",\"content\":\"instructions\"", body);
    Assert.Contains($"\"model\":\"{Providers.Of(chosen).Model}\"", body);
  }

  [Theory]
  [InlineData("http://localhost:11434/v1", "http://localhost:11434/v1/chat/completions")]
  [InlineData("http://127.0.0.1:1234/v1/", "http://127.0.0.1:1234/v1/chat/completions")]
  [InlineData("https://models.example.net/v1/chat/completions", "https://models.example.net/v1/chat/completions")]
  public async Task ACustomAddressMayBeThisPcOrHttps(string typed, string asked)
  {
    provider.Answer = """{"choices":[{"message":{"content":"ok"}}]}""";
    var settings = Settings(Provider.Custom, typed);
    settings.Model = "local-model";
    await Ask(settings, key: null);
    Assert.Equal(asked, provider.Requests[0].Address.ToString());
    Assert.False(provider.Requests[0].Headers.ContainsKey("Authorization"));
  }

  [Theory]
  [InlineData("http://models.example.net/v1")]
  [InlineData("http://192.168.1.20:11434/v1")]
  [InlineData("https://user:password@models.example.net/v1")]
  [InlineData("file:///C:/Windows/win.ini")]
  [InlineData("localhost:11434")]
  [InlineData("")]
  public async Task AnyOtherAddressIsRefusedBeforeARequest(string typed)
  {
    var settings = Settings(Provider.Custom, typed);
    settings.Model = "local-model";
    await Assert.ThrowsAsync<AssistantException>(() => Ask(settings));
    Assert.Empty(provider.Requests);
  }

  [Theory]
  [InlineData(HttpStatusCode.Unauthorized, "Claude refused the key")]
  [InlineData(HttpStatusCode.NotFound, "Claude does not know the model claude-opus-5-6")]
  [InlineData((HttpStatusCode)429, "Claude is busy or out of credit. Try again later")]
  [InlineData(HttpStatusCode.Redirect, "Claude sent the request elsewhere, which is not followed")]
  [InlineData(HttpStatusCode.BadGateway, "Claude has a problem of its own. Try again later")]
  public async Task AProblemIsSaidInPlainWordsWithoutTheAnswer(HttpStatusCode status, string message)
  {
    (provider.Status, provider.Answer) = (status, """{"error":{"message":"raw provider text"}}""");
    var problem = await Assert.ThrowsAsync<AssistantException>(() => Ask(Settings(Provider.Claude)));
    Assert.Equal(message, problem.Message);
  }

  [Fact]
  public async Task ARefusalAndAnUnreadableAnswerAreProblemsToo()
  {
    provider.Answer = """{"content":[],"stop_reason":"refusal"}""";
    Assert.Equal("Claude declined to answer", (await Assert.ThrowsAsync<AssistantException>(() => Ask(Settings(Provider.Claude)))).Message);
    provider.Answer = "<html>";
    Assert.Equal("Grok gave an answer that could not be read", (await Assert.ThrowsAsync<AssistantException>(() => Ask(Settings(Provider.Grok)))).Message);
  }

  // Questions and answers

  [Fact]
  public void TheTextOfADocumentIsSentOnlyWhenAllowed()
  {
    var rows = Rows("scan0001.pdf");
    string namesOnly = Assistant.Question(rows, new[] { "Invoices" }, sendsText: false);
    Assert.Contains("scan0001.pdf", namesOnly);
    Assert.Contains("Invoices", namesOnly);
    Assert.DoesNotContain("secret words", namesOnly);
    Assert.DoesNotContain(sandbox.Root, namesOnly.Replace(@"\\", @"\"));
    Assert.Contains("secret words inside", Assistant.Question(rows, new string[0], sendsText: true));
  }

  [Fact]
  public void AnAnswerFillsInFoldersAndNames()
  {
    var rows = Rows("scan0001.pdf", "Invoice 20418.pdf", "Budget.pdf");
    rows[1].Folder = "Invoices";
    rows[1].Source = Filing.Rules;
    string answer = """Here you go: [{"id":1,"folder":"Invoices","name":"2026-11 Hydro bill"},{"id":2,"folder":"","name":""},{"id":3,"folder":"Money","name":"Budget"}] Done.""";

    Assert.Equal(2, Assistant.Apply(answer, rows, Settings(Provider.Claude)));
    Assert.Equal(("Invoices", "2026-11 Hydro bill.pdf", "Claude"), (rows[0].Folder, rows[0].Name, rows[0].Source));
    Assert.Equal(("Invoices", null, Filing.Rules), (rows[1].Folder, rows[1].Name, rows[1].Source));
    Assert.Equal(("Money", null, "Claude"), (rows[2].Folder, rows[2].Name, rows[2].Source));
  }

  [Theory]
  [InlineData("""[{"id":1,"folder":"..\\..\\AppData\\Roaming\\Microsoft\\Windows\\Start Menu\\Programs\\Startup","name":""}]""")]
  [InlineData("""[{"id":1,"folder":"C:/Windows","name":"..\\..\\evil"}]""")]
  [InlineData("""[{"id":1,"folder":"","name":"CON"}]""")]
  [InlineData("""[{"id":7,"folder":"Invoices"}]""")]
  [InlineData("""[{"id":"1","folder":"Invoices"}]""")]
  [InlineData("""{"id":1,"folder":"Invoices"}""")]
  [InlineData("""[{"id":1,"folder":["Invoices"]}]""")]
  [InlineData("I will not answer in JSON.")]
  [InlineData("[[[")]
  public void AnAnswerThatIsNotOnePlainNameChangesNothing(string answer)
  {
    var rows = Rows("scan0001.pdf");
    Assert.Equal(0, Assistant.Apply(answer, rows, Settings(Provider.Claude)));
    Assert.False(rows[0].HasAny);
  }

  [Fact]
  public void NamesAreIgnoredWhenNotAskedFor()
  {
    var rows = Rows("scan0001.pdf");
    var settings = Settings(Provider.OpenAI);
    settings.SuggestsNames = false;
    Assistant.Apply("""[{"id":1,"folder":"Invoices","name":"Hydro bill"}]""", rows, settings);
    Assert.Equal(("Invoices", null, "OpenAI"), (rows[0].Folder, rows[0].Name, rows[0].Source));
    Assert.Contains("Leave name empty.", Assistant.Instructions(false));
  }

  [Fact]
  public async Task ManyFilesAreAskedInSeveralQuestions()
  {
    provider.Answer = """{"choices":[{"message":{"content":"[{\"id\":1,\"folder\":\"Invoices\"}]"}}]}""";
    var rows = Rows(Enumerable.Range(1, 45).Select(number => $"scan{number}.pdf").ToArray());
    var steps = new List<int>();
    using var client = new AssistantClient(provider);
    int changed = await Assistant.AskAsync(client, Settings(Provider.OpenAI), MadeUpKey, rows, new string[0], steps.Add, CancellationToken.None);

    Assert.Equal(3, provider.Requests.Count);
    Assert.Equal(new[] { 20, 40, 45 }, steps);
    Assert.Equal(3, changed);
    Assert.Equal(new[] { 0, 20, 40 }, Enumerable.Range(0, 45).Where(index => rows[index].Folder == "Invoices"));
  }

  // Settings

  [Fact]
  public void SettingsAreKeptAndTheKeyIsNeverStoredReadable()
  {
    var store = new AssistantStore(sandbox.Places.SettingsFolder);
    Assert.Equal(Provider.Off, store.Load().Provider);
    Assert.True(store.Load().SuggestsNames);
    Assert.False(store.Load().SendsText);

    var settings = store.Load();
    settings.Provider = Provider.Grok;
    settings.Model = "grok-next";
    settings.SendsText = true;
    store.Save(settings);
    store.SaveKey(Provider.Grok, "  " + MadeUpKey + " ");

    var loaded = store.Load();
    Assert.Equal((Provider.Grok, "grok-next", true, true), (loaded.Provider, loaded.Model, loaded.SendsText, loaded.HasKey));
    Assert.True(loaded.IsReady);
    Assert.Equal("claude-opus-5-6", loaded.ModelOf(Provider.Claude));
    Assert.Equal(MadeUpKey, store.ReadKey(Provider.Grok));
    Assert.Null(store.ReadKey(Provider.Claude));
    Assert.DoesNotContain(MadeUpKey, File.ReadAllText(Path.Combine(sandbox.Places.SettingsFolder, "Assistant.txt")));

    store.Save(loaded);
    Assert.Equal(MadeUpKey, store.ReadKey(Provider.Grok));
    store.ForgetKey(Provider.Grok);
    Assert.Null(store.ReadKey(Provider.Grok));
    Assert.False(store.Load().IsReady);
  }

  [Theory]
  [InlineData("sk-ant-api03-AbC_123-xyz", true)]
  [InlineData("AIzaSyD-9tSrke72PouQMnMX-a7eZSW0jkFMBWY", true)]
  [InlineData("two words", false)]
  [InlineData("line\r\nX-Injected: 1", false)]
  [InlineData("cl\u00E9", false)]
  [InlineData("", false)]
  public void AKeyIsOneRunOfPlainLetters(string key, bool isKey)
  {
    Assert.Equal(isKey, AssistantStore.IsKey(key));
    var store = new AssistantStore(sandbox.Places.SettingsFolder);
    if (isKey) store.SaveKey(Provider.Claude, key);
    else Assert.Throws<ArgumentException>(() => store.SaveKey(Provider.Claude, key));
    Assert.Equal(isKey ? key : null, store.ReadKey(Provider.Claude));
  }

  [Fact]
  public async Task NothingIsAskedWithoutAKeyOrWithOneThatCannotBeAKey()
  {
    Assert.Equal("Save a key for Claude first", (await Assert.ThrowsAsync<AssistantException>(() => Ask(Settings(Provider.Claude), key: null))).Message);
    await Assert.ThrowsAsync<AssistantException>(() => Ask(Settings(Provider.OpenAI), key: "key\r\nHost: elsewhere.example"));
    Assert.Empty(provider.Requests);
  }

  [Fact]
  public void ADamagedSettingsFileReadsAsOff()
  {
    Directory.CreateDirectory(sandbox.Places.SettingsFolder);
    File.WriteAllText(Path.Combine(sandbox.Places.SettingsFolder, "Assistant.txt"), "provider\t99\nkey.Claude\tnot base64!\nmodel.Nobody\tx\nnoise\n");
    var store = new AssistantStore(sandbox.Places.SettingsFolder);
    Assert.Equal(Provider.Off, store.Load().Provider);
    Assert.Null(store.ReadKey(Provider.Claude));
  }

  [Fact]
  public void ACustomServerNeedsNoKeyButAModel()
  {
    var settings = Settings(Provider.Custom);
    Assert.False(settings.IsReady);
    settings.Model = "llama";
    Assert.True(settings.IsReady);
    Assert.False(Settings(Provider.Claude).IsReady);
  }
}
