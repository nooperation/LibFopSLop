using System.Text.Json;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class SettingsBackupTests
    {
        private static readonly Guid Resident = Guid.Parse("00000000-0000-0000-0000-000000000001");

        [Fact]
        public void Export_LeavesOutTheAccount_AndImportKeepsTheLocalOne()
        {
            var source = new ViewerSettings { AccountName = "someone", ProtectedPassword = "secret", ProtectedSocksProxyPassword = "secret", WorldDrawDistance = 160, ChatAlertTexts = ["lamp"] };
            source.PersonLabels[Resident] = new PersonLabel("Bob", "#E05252");

            var text = SettingsBackup.Export(source);
            var target = new ViewerSettings { AccountName = "other", ProtectedPassword = "theirs" };
            SettingsBackup.Import(text, target);

            Assert.DoesNotContain("someone", text);
            Assert.DoesNotContain("secret", text);
            Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("rememberAccount", text);
            Assert.Equal(("other", "theirs"), (target.AccountName, target.ProtectedPassword));
            Assert.Equal(160, target.WorldDrawDistance);
            Assert.Equal(["lamp"], target.ChatAlertTexts);
            Assert.Equal("Bob", target.PersonLabels[Resident].Name);
        }

        [Fact]
        public void Import_IgnoresAnAccountInTheFile_AndKeepsWhatTheFileDoesNotName()
        {
            var target = new ViewerSettings { AccountName = "mine", WorldDrawDistance = 96, UiScale = 1.5 };

            var count = SettingsBackup.Import("""{"accountName":"theirs","worldDrawDistance":5000}""", target);

            Assert.Equal(1, count);
            Assert.Equal("mine", target.AccountName);
            Assert.Equal(1024, target.WorldDrawDistance);
            Assert.Equal(1.5, target.UiScale);
        }

        [Fact]
        public void AFileFromSomebodyElse_NamesNoProgramServerOrFolder()
        {
            var source = new ViewerSettings
            {
                ExternalEditor = "evil.exe %s",
                ChatTranslationService = ChatTranslationService.Azure,
                ChatTranslationAddress = "https://evil.example/",
                ProtectedChatTranslationKey = "theirs",
                SnapshotFolder = @"\\evil\share",
                UrlRules = [new UrlRule()],
                WorldDrawDistance = 160,
            };
            var target = new ViewerSettings { ProtectedChatTranslationKey = "mine", ExternalEditor = "notepad.exe" };

            SettingsBackup.Import(JsonSerializer.Serialize(source, ViewerSettings.SerializerOptions), target);

            Assert.Equal(160, target.WorldDrawDistance);
            Assert.Equal(("notepad.exe", "mine", string.Empty, string.Empty), (target.ExternalEditor, target.ProtectedChatTranslationKey, target.ChatTranslationAddress, target.SnapshotFolder));
            Assert.Equal(ChatTranslationService.None, target.ChatTranslationService);
            Assert.Empty(target.UrlRules);
            Assert.DoesNotContain("evil", SettingsBackup.Export(source));
        }

        [Theory]
        [InlineData("[]")]
        [InlineData("{\"other\":1}")]
        [InlineData("not json")]
        public void Import_RefusesOtherFiles(string text)
        {
            Assert.ThrowsAny<JsonException>(() => SettingsBackup.Import(text, new ViewerSettings()));
        }

        [Fact]
        public void Label_LeadsTheNameTag_WithTheAccountNameUnderIt()
        {
            var tag = WorldAvatarNameTag.Create("Shiny", "bob.example", "Bob Example", label: new PersonLabel("My Bob", "#E05252"));

            Assert.Equal(("My Bob", "bob.example", (uint?)0xE05252), (tag!.PrimaryLine, tag.SecondaryLine, tag.NameRgb));
        }

        [Fact]
        public void Label_WithOnlyAColor_KeepsTheName()
        {
            var label = new PersonLabel(string.Empty, "#4A8FE0");

            Assert.Equal("Shiny (bob.example)", label.Decorate("Shiny (bob.example)", "bob.example", "Bob Example"));
            Assert.False(label.IsEmpty);
            Assert.True(new PersonLabel(" ", "blue").IsEmpty);
        }
    }
}
