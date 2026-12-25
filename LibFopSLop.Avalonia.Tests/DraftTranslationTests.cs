using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class DraftTranslationTests
{
    [Theory]
    [InlineData("hello there", "[hello there]")]
    [InlineData("  hello\n", "  [hello]\n")]
    [InlineData("/me waves", "/me [waves]")]
    [InlineData("12 :) ...", "12 :) ...")]
    [InlineData("look at https://secondlife.com/ now", "[look at] https://secondlife.com/ [now]")]
    [InlineData("hi @Anna Smith, come", "[hi] @Anna Smith[, come]")]
    [InlineData("mail@Anna", "[mail@Anna]")]
    public void OnlyWordsAreTranslated(string draft, string expected)
    {
        var parts = DraftTranslation.Split(draft, ["Anna", "Anna Smith"]);

        Assert.Equal(expected, string.Concat(parts.Select(static part => part.IsKept ? part.Text : $"[{part.Text}]")));
    }

    [Theory]
    [InlineData("/5 open", true)]
    [InlineData("/dance", true)]
    [InlineData("/me's hat", false)]
    [InlineData("open", false)]
    public void LinesForScriptsAndGesturesAreCommands(string draft, bool expected)
    {
        Assert.Equal(expected, DraftTranslation.IsCommand(draft));
    }

    [Fact]
    public void TheLanguageOfTheChatComesFirst()
    {
        var languages = MainViewModel.OrderDraftLanguages("PT-BR", "de");

        Assert.Equal(["pt", "de", "en"], languages.Take(3).Select(static language => language.Code));
        Assert.Equal(ChatTranslator.Languages.Count, languages.Count);
        Assert.Equal("de", MainViewModel.OrderDraftLanguages(string.Empty, "de")[0].Code);
    }
}
