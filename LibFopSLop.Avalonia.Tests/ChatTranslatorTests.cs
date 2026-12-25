using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ChatTranslatorTests
{
    private static ChatMessage Line(string text, ChatMessageKind kind = ChatMessageKind.Nearby, ChatSenderKind sender = ChatSenderKind.Agent, bool isOwn = false) =>
        ChatMessage.Create(DateTimeOffset.Now, Guid.NewGuid(), "Someone", text, kind, isOwn, new ViewerSettings { ShowTimestamps = false }, "Place", sender);

    [Theory]
    [InlineData(ChatTranslationService.Google, "zh-Hans", "https://www.googleapis.com/language/translate/v2?key=a%26b", "\"target\":\"zh-CN\"")]
    [InlineData(ChatTranslationService.Azure, "zh-Hant", "https://api.cognitive.microsofttranslator.com/translate?api-version=3.0&to=zh-Hant", "[{\"Text\":\"hola\"}]")]
    [InlineData(ChatTranslationService.DeepL, "de", "https://api.deepl.com/v2/translate", "\"target_lang\":\"DE\"")]
    public async Task RequestsGoToTheChosenService(ChatTranslationService service, string language, string address, string part)
    {
        using var request = ChatTranslator.CreateRequest(new(service, "a&b", language), "hola");

        Assert.Equal(address, request.RequestUri!.AbsoluteUri);
        var body = await request.Content!.ReadAsStringAsync();
        Assert.Contains(part, body);
        Assert.Contains("hola", body);
        Assert.DoesNotContain("a&b", body);
    }

    [Fact]
    public void FreeDeepLKeysUseTheFreeServer()
    {
        using var request = ChatTranslator.CreateRequest(new(ChatTranslationService.DeepL, "key:fx", "en"), "hola");

        Assert.Equal("api-free.deepl.com", request.RequestUri!.Host);
        Assert.Equal("DeepL-Auth-Key key:fx", string.Join(' ', request.Headers.GetValues("Authorization")));
    }

    [Theory]
    [InlineData("http://example.com/")]
    [InlineData("example.com")]
    [InlineData("file:///c:/x")]
    public void TheKeyIsOnlySentEncrypted(string address) =>
        Assert.Throws<ChatTranslationException>(() => ChatTranslator.ReadAddress(address));

    [Theory]
    [InlineData("https://mine.example.com", "https://mine.example.com/")]
    [InlineData("http://127.0.0.1:81/x", "http://127.0.0.1:81/x/")]
    [InlineData(" ", ChatTranslator.UsualAzureAddress)]
    public void AddressesOfAzureResources(string address, string expected) =>
        Assert.Equal(expected, ChatTranslator.ReadAddress(address).AbsoluteUri);

    [Theory]
    [InlineData(ChatTranslationService.Google, "{\"data\":{\"translations\":[{\"translatedText\":\"hello & bye\",\"detectedSourceLanguage\":\"es\"}]}}", "es")]
    [InlineData(ChatTranslationService.Azure, "[{\"detectedLanguage\":{\"language\":\"es\",\"score\":1.0},\"translations\":[{\"text\":\"hello & bye\",\"to\":\"en\"}]}]", "es")]
    [InlineData(ChatTranslationService.DeepL, "{\"translations\":[{\"detected_source_language\":\"ES\",\"text\":\"hello & bye\"}]}", "ES")]
    public void AnswersAreRead(ChatTranslationService service, string body, string language) =>
        Assert.Equal(new ChatTranslation("hello & bye", language), ChatTranslator.ReadResponse(service, HttpStatusCode.OK, body));

    [Theory]
    [InlineData(200, "[]", "cannot be read")]
    [InlineData(200, "<html>", "cannot be read")]
    [InlineData(200, "[{\"translations\":[{\"text\":5}]}]", "cannot be read")]
    [InlineData(401, "{\"error\":{\"code\":401000,\"message\":\"Bad key.\"}}", "key. It says: Bad key.")]
    [InlineData(456, "{\"message\":\"Quota exceeded\"}", "used up")]
    [InlineData(500, "", "(500)")]
    public void FailuresAreExplained(int status, string body, string expected) =>
        Assert.Contains(expected, Assert.Throws<ChatTranslationException>(
            () => ChatTranslator.ReadResponse(ChatTranslationService.Azure, (HttpStatusCode)status, body)).Message);

    [Fact]
    public async Task RedirectsAreNotFollowed()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            _ = await stream.ReadAsync(new byte[4096]);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 307 Moved\r\nLocation: http://127.0.0.1:{port}/other\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
        });

        using var translator = new ChatTranslator();
        var exception = await Assert.ThrowsAsync<ChatTranslationException>(
            () => translator.TranslateAsync(new(ChatTranslationService.Azure, "key", "en", $"http://127.0.0.1:{port}/"), "hola", CancellationToken.None));

        await server;
        Assert.Contains("(307)", exception.Message);
        Assert.False(listener.Pending());
    }

    [Theory]
    [InlineData("", "de-AT", "de")]
    [InlineData("", "zh-TW", "zh-Hant")]
    [InlineData("", "zh-CN", "zh-Hans")]
    [InlineData("", "sv-SE", "en")]
    [InlineData("ja", "de-DE", "ja")]
    public void TheLanguageOfTheComputerIsUsual(string chosen, string culture, string expected) =>
        Assert.Equal(expected, MainViewModel.ResolveTranslationLanguage(chosen, CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public void LinksAreSentByTheirTextAndLinesOfOnlyLinksAreNot()
    {
        var id = Guid.NewGuid();
        var withLink = MainViewModel.TranslatableText(Line($"hola secondlife:///app/agent/{id}/about amigo"), null);

        Assert.StartsWith("hola ", withLink);
        Assert.EndsWith(" amigo", withLink);
        Assert.DoesNotContain(id.ToString(), withLink);
        Assert.Empty(MainViewModel.TranslatableText(Line("https://example.com/page"), null));
        Assert.Empty(MainViewModel.TranslatableText(Line("12:30 :-)"), null));
    }

    [Fact]
    public void OnlyWhatIsAskedForIsTranslatedByItself()
    {
        var off = new ViewerSettings();
        var chat = new ViewerSettings { TranslateChat = true };
        var all = new ViewerSettings { TranslateChat = true, TranslateInstantMessages = true, TranslateObjectChat = true };

        Assert.False(MainViewModel.IsTranslatedByItself(Line("hola"), off));
        Assert.True(MainViewModel.IsTranslatedByItself(Line("hola"), chat));
        Assert.True(MainViewModel.IsTranslatedByItself(Line("hola", ChatMessageKind.Group), chat));
        Assert.False(MainViewModel.IsTranslatedByItself(Line("hola", isOwn: true), all));
        Assert.False(MainViewModel.IsTranslatedByItself(Line("hola", ChatMessageKind.Direct), chat));
        Assert.True(MainViewModel.IsTranslatedByItself(Line("hola", ChatMessageKind.Direct), all));
        Assert.False(MainViewModel.IsTranslatedByItself(Line("hola", sender: ChatSenderKind.Object), chat));
        Assert.True(MainViewModel.IsTranslatedByItself(Line("hola", sender: ChatSenderKind.Object), all));
        Assert.False(MainViewModel.IsTranslatedByItself(Line("hola", ChatMessageKind.Presence), all));
        Assert.False(MainViewModel.IsTranslatedByItself(Line("hola", ChatMessageKind.System, ChatSenderKind.System), all));
    }

    [Fact]
    public void ATranslationIsAddedAndCanBeReplaced()
    {
        var line = Line("hola");
        var first = line.WithTranslation("hi");
        var second = first.WithTranslation("hello");

        Assert.Equal(line.DisplayText + " (hi)", first.DisplayText);
        Assert.Equal(line.DisplayText + " (hello)", second.DisplayText);
        Assert.Equal(line.AccessibleText + ". Translation: hello", second.AccessibleText);
        Assert.Equal("hola", second.MessageText);
    }

    [Fact]
    public void AKeyIsNeverPrinted() =>
        Assert.DoesNotContain("secret", new ChatTranslationAccount(ChatTranslationService.DeepL, "secret", "en").ToString());
}
