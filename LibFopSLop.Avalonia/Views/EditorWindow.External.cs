using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// A script open in another program (LLScriptEdCore::openInExternalEditor, llpreviewscript.cpp:1155): saving there puts the
    /// text in this window and saves the script; saving here writes the file.
    /// </summary>
    public partial class EditorWindow
    {
        private readonly DispatcherTimer _externalTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
        private WatchedScriptFile? _externalFile;
        private bool _externalSaving;

        /// <summary>The file the script is open in elsewhere (diagnostics).</summary>
        internal string? ExternalFilePath => _externalFile?.Path;

        private void InitializeExternalEditor()
        {
            _externalTimer.Tick += async (_, _) => await TakeExternalChangeAsync();
            if (ViewModel is { Live: { } live } editor)
            {
                void TakeSaved(Guid objectId, Guid itemId, string text)
                {
                    if (objectId == live.ObjectId && itemId == editor.ItemId)
                    {
                        editor.TakeSavedElsewhere(text);
                    }
                }

                editor.Owner.EditorSharing.TextSaved += TakeSaved;
                Closed += (_, _) => editor.Owner.EditorSharing.TextSaved -= TakeSaved;
            }

            Closed += (_, _) =>
            {
                if (ViewModel is { IsScript: true } view)
                {
                    view.Owner.EditorSharing.UnshareScript(view.Live?.ObjectId ?? Guid.Empty, view.ItemId);
                }

                _externalTimer.Stop();
                _externalFile?.Dispose();
                _externalFile = null;
            };
        }

        private void OnOpenExternallyClick(object? sender, RoutedEventArgs e) => OpenExternally();

        private void OnOpenInCodeClick(object? sender, RoutedEventArgs e) => _ = OpenInCodeAsync(launch: true);

        /// <summary>
        /// openInVSCode (llpreviewscript.cpp): a script in an object you may change opens together with the object, any other from a file.
        /// </summary>
        internal async Task<bool> OpenInCodeAsync(bool launch)
        {
            if (ViewModel is not { IsScript: true } view)
            {
                return false;
            }

            if (view.IsBusy)
            {
                view.ReportStatus("Wait until the script has loaded.");
                return false;
            }

            var sharing = view.Owner.EditorSharing;
            var objectId = view.Live?.ObjectId ?? Guid.Empty;
            var rootId = Guid.Empty;
            string error;
            if (view.Live is not null && view.CanSave)
            {
                if (view.IsDirty)
                {
                    view.ReportFileError("Save the script first; Visual Studio Code opens it as it is in the object.");
                    return false;
                }

                error = sharing.IsShared(objectId) ? string.Empty : await sharing.ShareObjectAsync(objectId);
                rootId = sharing.RootOfShared(objectId);
            }
            else
            {
                error = WriteExternalFile(view) ? await sharing.ShareScriptAsync(objectId, view.ItemId, view.ItemName) : view.ErrorMessage;
            }

            var script = rootId == Guid.Empty ? EditorLink.EditorLinkScripts.SubscriptionId(objectId, view.ItemId) : view.ItemId.ToString("D");
            if (error.Length == 0 && launch)
            {
                error = EditorLink.EditorLinkLauncher.Open(EditorLink.EditorLinkLauncher.AddressFor(sharing.Port, rootId, script));
            }

            if (error.Length > 0)
            {
                view.ReportFileError(error);
                return false;
            }

            if (rootId == Guid.Empty)
            {
                _externalTimer.Start();
            }

            view.ReportStatus(rootId != Guid.Empty ? "Open in Visual Studio Code, together with the object."
                : view.CanSave ? "Open in Visual Studio Code. Saving there saves the script; keep this window open."
                : "Open in Visual Studio Code. You cannot save this script, so changes there stay on this computer.");
            return true;
        }

        /// <summary>Puts the script in the file the other program opens and watches it.</summary>
        private bool WriteExternalFile(ViewModels.EditorViewModel view)
        {
            try
            {
                var folder = EditorLink.EditorLinkService.FileFolder;
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, ExternalEditor.FileNameFor(view.ItemName, view.Live?.ObjectId ?? Guid.Empty, view.ItemId, view.IsLuauLanguage));
                if (_externalFile is not null && _externalFile.Path != path)
                {
                    // The language was changed, and with it the ending of the name
                    _externalFile.Dispose();
                    _externalFile = null;
                }

                _externalFile ??= new WatchedScriptFile(path);
                _externalFile.Write(view.Text);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                view.ReportFileError($"The script could not be written to a file: {exception.Message}");
                return false;
            }

            return true;
        }

        /// <summary>Opens the script in the program from the settings; false when that did not work.</summary>
        internal bool OpenExternally()
        {
            if (ViewModel is not { IsScript: true } view)
            {
                return false;
            }

            if (view.IsBusy)
            {
                view.ReportStatus("Wait until the script has loaded.");
                return false;
            }

            if (WriteExternalFile(view) == false || _externalFile is null)
            {
                return false;
            }

            if (EditorLink.EditorLinkLauncher.IsVisualStudioCode(view.Owner.Settings.ExternalEditor))
            {
                // Its Second Life extension looks for the viewer when it sees such a file
                _ = view.Owner.EditorSharing.ShareScriptAsync(view.Live?.ObjectId ?? Guid.Empty, view.ItemId, view.ItemName);
            }

            var error = ExternalEditor.Open(view.Owner.Settings.ExternalEditor, _externalFile.Path);
            DiagnosticsHub.Record("external-editor", error.Length == 0 ? "Script opened in another program." : "The other program did not open.", new
            {
                itemId = view.ItemId,
                file = _externalFile.Path,
                error,
            });
            if (error.Length > 0)
            {
                view.ReportFileError(error);
                return false;
            }

            _externalTimer.Start();
            view.ReportStatus(view.CanSave
                ? "Open in the other program. Saving there saves the script; keep this window open."
                : "Open in the other program. You cannot save this script, so changes there stay on this computer.");
            return true;
        }

        private async Task TakeExternalChangeAsync()
        {
            if (_externalSaving || _externalFile is null || ViewModel is not { IsBusy: false, CanSave: true } view
                || _externalFile.ReadChange() is not { } text)
            {
                return;
            }

            _externalSaving = true;
            try
            {
                if (view.LoadFromFileText(text) == false || view.IsDirty == false)
                {
                    return;
                }

                await view.SaveNowAsync();
                DiagnosticsHub.Record("external-editor", "Script saved from another program.", new
                {
                    itemId = view.ItemId,
                    length = view.Text.Length,
                    status = view.Status,
                    errors = view.Errors.Count,
                });
            }
            finally
            {
                _externalSaving = false;
            }
        }

        /// <summary>After every save: the file gets the text and the messages of the compiler.</summary>
        private void UpdateExternalFile()
        {
            if (_externalFile is null || ViewModel is not { } view)
            {
                return;
            }

            view.Owner.EditorSharing.ReportCompiled(
                view.Live?.ObjectId ?? Guid.Empty, view.ItemId, view.Errors.Count == 0, view.IsRunning, [.. view.Errors], view.CompileTarget.Value is "luau" or "lsl-luau");

            try
            {
                if (_externalSaving == false)
                {
                    _externalFile.Write(view.Text);
                }

                _externalFile.WriteErrors(view.Errors.Select(static row => row.Text).ToArray(), TrueTime.Now);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                view.ReportFileError($"The file open in the other program could not be written: {exception.Message}");
            }
        }

        private async void OnChooseExternalClick(object? sender, RoutedEventArgs e)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose the program to edit scripts with",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Programs") { Patterns = OperatingSystem.IsWindows() ? ["*.exe", "*.cmd", "*.bat"] : ["*"] }],
            });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path || ViewModel is not { } view)
            {
                return;
            }

            view.Owner.Settings.ExternalEditor = $"\"{path}\" \"{ExternalEditor.FileMarker}\"";
            view.Owner.Settings.Save();
            view.ReportStatus($"Scripts open in {Path.GetFileNameWithoutExtension(path)} from now on.");
        }
    }
}
