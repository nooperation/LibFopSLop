using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class DebugSettingsTests
    {
        private static DebugSettingRow Row(string name) =>
            Assert.Single(DebugSettingsViewModel.BuildRows(new Dictionary<string, string>()), row => row.Name == name);

        [Fact]
        public void ListsSimpleSettingsButNeverThePasswordOrComplexValues()
        {
            var names = DebugSettingsViewModel.BuildRows(new Dictionary<string, string>()).Select(row => row.Name).ToHashSet();

            Assert.Contains(nameof(ViewerSettings.ShowScriptErrors), names);
            Assert.Contains(nameof(ViewerSettings.UiScale), names);
            Assert.Contains(nameof(ViewerSettings.Theme), names);
            Assert.DoesNotContain(nameof(ViewerSettings.ProtectedPassword), names);
            Assert.DoesNotContain(nameof(ViewerSettings.LightColors), names);
        }

        [Fact]
        public void RowsParseTheirOwnTypeAndMarkChangedValues()
        {
            var settings = new ViewerSettings();
            var flag = Row(nameof(ViewerSettings.ShowScriptErrors));
            var scale = Row(nameof(ViewerSettings.UiScale));
            var theme = Row(nameof(ViewerSettings.Theme));
            Assert.Equal(DebugSettingKind.Boolean, flag.Kind);
            Assert.Equal(DebugSettingKind.Number, scale.Kind);
            Assert.Equal("F64", scale.TypeName);
            Assert.Equal(DebugSettingKind.Choice, theme.Kind);

            Assert.True(scale.TryParse("1.25", out var parsedScale));
            Assert.Equal(1.25, parsedScale);
            Assert.False(scale.TryParse("big", out _));
            Assert.False(scale.TryParse("NaN", out _));
            Assert.True(flag.TryParse("false", out var parsedFlag));
            Assert.Equal(false, parsedFlag);
            Assert.False(theme.TryParse("NoSuchTheme", out _));

            scale.Refresh(settings);
            Assert.False(scale.IsChanged);
            Assert.Equal(string.Empty, scale.Marker);
            scale.Write(settings, 1.25);
            scale.Refresh(settings);
            Assert.True(scale.IsChanged);
            Assert.Equal("*", scale.Marker);
            Assert.Equal("1.25", scale.ValueText);
            scale.ResetTo(settings);
            scale.Refresh(settings);
            Assert.False(scale.IsChanged);
            Assert.Equal(1.0, settings.UiScale);
        }

        [Fact]
        public void CommentsComeFromTheBuildDocumentationFile()
        {
            var comments = DebugSettingsViewModel.LoadComments();

            Assert.True(comments.TryGetValue(nameof(ViewerSettings.ShowScriptErrors), out var comment));
            Assert.StartsWith("Official ShowScriptErrors", comment);
            Assert.DoesNotContain("\n", comment);
        }
    }
}
