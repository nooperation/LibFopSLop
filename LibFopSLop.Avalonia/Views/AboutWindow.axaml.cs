using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>About the viewer, with what a helper asks for (LLFloaterAbout, llfloaterabout.cpp).</summary>
    public partial class AboutWindow : Window
    {
        public AboutWindow()
        {
            InitializeComponent();
        }

        public AboutWindow(SupportInfo info, SecondLifeClient? client)
            : this()
        {
            SupportText.Text = info.ToText(DateTimeOffset.Now);
            Opened += async (_, _) => await ShowReleaseNotesAsync(client);
        }

        /// <summary>The page about the simulator version of this region; the region answers with its address (llfloaterabout.cpp:213-290).</summary>
        private async Task ShowReleaseNotesAsync(SecondLifeClient? client)
        {
            if (client is null)
            {
                return;
            }

            string outcome;
            try
            {
                var notes = await client.Diagnostics.GetServerReleaseNotesAsync();
                outcome = notes.Location?.ToString() ?? $"none, status {notes.Status}";
                if (notes.Location is { Scheme: "https" or "http" } page)
                {
                    LinkText.SetText(ReleaseNotes, $"What is new in this region's simulator: {page}");
                    ReleaseNotes.IsVisible = true;
                }
            }
            catch (Exception exception)
            {
                // Without the address the line stays away; the version is in the text
                outcome = ErrorText.Describe(exception);
            }

            DiagnosticsHub.Record("about", "Release notes of the simulator read.", new { outcome });
        }

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            if (Clipboard is not { } clipboard)
            {
                return;
            }

            try
            {
                await clipboard.SetTextAsync(SupportText.Text ?? string.Empty);
                CopyButton.Content = "Copied";
            }
            catch (Exception exception)
            {
                CopyButton.Content = "Could not copy";
                DiagnosticsHub.Record("about", "Copy failed.", new { error = exception.Message });
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
