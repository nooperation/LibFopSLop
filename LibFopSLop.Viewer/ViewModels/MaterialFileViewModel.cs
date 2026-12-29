using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Client.Models;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>A picture of a material in the list: what it is for, its sizes and how it will look.</summary>
    public sealed class MaterialFileTexture(SurfaceTexture texture) : ObservableObject
    {
        private Bitmap? _image;

        public SurfaceTexture Texture { get; } = texture;

        public string Label { get; } = texture.Map switch
        {
            SurfaceMap.BaseColor => "Base colour",
            SurfaceMap.MetallicRoughness => "Metal, roughness, shade",
            SurfaceMap.Emissive => "Glow",
            _ => "Normal",
        };

        public string Name => Texture.Name;

        public string Size => Texture.SourceWidth == Texture.Width && Texture.SourceHeight == Texture.Height
            ? $"{Texture.Width} x {Texture.Height}"
            : $"{Texture.SourceWidth} x {Texture.SourceHeight}, uploaded as {Texture.Width} x {Texture.Height}";

        public Bitmap? Image { get => _image; internal set => SetProperty(ref _image, value); }
    }

    /// <summary>One material of the file.</summary>
    public sealed class MaterialFileRow : ObservableObject
    {
        private readonly Action _changed;
        private bool _isChosen = true;
        private bool _doubleSided;
        private bool _isDone;
        private string _name;
        private IReadOnlyList<MaterialFileTexture> _textures = [];

        internal MaterialFileRow(ImportedSurface surface, string name, Action changed)
        {
            Surface = surface;
            _name = name;
            _changed = changed;
        }

        public ImportedSurface Surface { get; }

        public bool IsChosen
        {
            get => _isChosen;
            set
            {
                if (SetProperty(ref _isChosen, value))
                {
                    _changed();
                }
            }
        }

        public string Name
        {
            get => _name;
            set
            {
                if (SetProperty(ref _name, value ?? string.Empty))
                {
                    _changed();
                }
            }
        }

        /// <summary>Off whatever the file says, as most programs that write glTF turn it on for no reason (SL-19392).</summary>
        public bool DoubleSided { get => _doubleSided; set => SetProperty(ref _doubleSided, value); }

        public bool IsDone
        {
            get => _isDone;
            internal set
            {
                if (SetProperty(ref _isDone, value))
                {
                    OnPropertyChanged(nameof(CanChange));
                }
            }
        }

        public bool CanChange => IsDone == false;

        public IReadOnlyList<MaterialFileTexture> Textures { get => _textures; internal set => SetProperty(ref _textures, value); }

        public string Facts
        {
            get
            {
                var color = Surface.BaseColor;
                var glow = Surface.Emissive;
                var parts = new List<string>
                {
                    $"Colour #{Channel(color.X):X2}{Channel(color.Y):X2}{Channel(color.Z):X2}{(color.W < 1 ? $", {color.W:P0} opaque" : string.Empty)}",
                    $"metal {Surface.Metallic:P0}",
                    $"roughness {Surface.Roughness:P0}",
                    glow == System.Numerics.Vector3.Zero ? "no glow" : $"glow #{Channel(glow.X):X2}{Channel(glow.Y):X2}{Channel(glow.Z):X2}",
                    Surface.AlphaMode switch
                    {
                        PbrAlphaMode.Blend => "see-through where the picture is",
                        PbrAlphaMode.Mask => $"cut out below {Surface.AlphaCutoff:0.##}",
                        _ => "opaque",
                    },
                };
                return string.Join(", ", parts) + (Surface.DoubleSided ? ". The file wants both sides shown; most materials do not need it." : ".");
            }
        }

        /// <summary>What a screen reader says for the row.</summary>
        public override string ToString() => Name;

        private static byte Channel(float linear)
        {
            linear = Math.Clamp(linear, 0, 1);
            return (byte)MathF.Round(255 * (linear <= 0.0031308f ? linear * 12.92f : (1.055f * MathF.Pow(linear, 1 / 2.4f)) - 0.055f));
        }
    }

    /// <summary>The materials of a .gltf or .glb file, uploaded into the inventory (LLMaterialEditor::loadMaterialFromFile).</summary>
    public sealed class MaterialFileViewModel : ObservableObject, IDisposable
    {
        private const int PreviewSize = 96;
        private readonly MainViewModel _owner;
        private readonly SurfaceUploader _uploader;
        private readonly CancellationTokenSource _closed = new();
        private readonly IReadOnlyList<string> _fileNotes;
        private MaterialFileRow? _selected;
        private string _status = string.Empty;
        private string _errorMessage = string.Empty;
        private string _notes = string.Empty;
        private bool _allowLarge;
        private bool _isBusy;

        private MaterialFileViewModel(MainViewModel owner, string path, ImportedSurfaces file)
        {
            _owner = owner;
            _uploader = new SurfaceUploader(owner, text => Status = text);
            FileName = Path.GetFileName(path);
            _fileNotes = file.Notes;
            _allowLarge = owner.BulkUpload2KTextures;
            var stem = Path.GetFileNameWithoutExtension(path);
            Materials = [.. file.Surfaces.Select((surface, index) => new MaterialFileRow(surface, SurfaceUploader.ItemName(stem, surface.Name, file.SceneName, index, file.Surfaces.Count), Refresh))];
            UploadCommand = new AsyncRelayCommand(UploadAsync, CanUpload, ReportError);
            PlanTextures();
            Selected = Materials[0];
        }

        /// <exception cref="ModelImportException">The file cannot be used; the message says why.</exception>
        public static async Task<MaterialFileViewModel> OpenAsync(MainViewModel owner, string path)
        {
            var file = await Task.Run(() => ImportedSurfaces.Load(path)).ConfigureAwait(true);
            var made = new MaterialFileViewModel(owner, path, file);
            DiagnosticsHub.Record("material-file", "Opened.", new
            {
                file = made.FileName,
                materials = made.Materials.Select(static row => new { row.Name, row.Facts, textures = row.Textures.Select(static item => new { item.Label, item.Name, item.Size }) }),
                made.Notes,
            });
            return made;
        }

        public string FileName { get; }

        public IReadOnlyList<MaterialFileRow> Materials { get; }

        public string Summary => Materials.Count == 1 ? "1 material" : $"{Materials.Count} materials";

        public MaterialFileRow? Selected
        {
            get => _selected;
            set
            {
                if (SetProperty(ref _selected, value) && value is not null)
                {
                    _ = ShowPicturesAsync(value);
                }
            }
        }

        public bool AllowLarge
        {
            get => _allowLarge;
            set
            {
                if (SetProperty(ref _allowLarge, value))
                {
                    PlanTextures();
                    Refresh();
                    if (Selected is { } row)
                    {
                        _ = ShowPicturesAsync(row);
                    }
                }
            }
        }

        public string Notes { get => _notes; private set => SetProperty(ref _notes, value); }

        public string Status { get => _status; private set => SetProperty(ref _status, value); }

        public string ErrorMessage
        {
            get => _errorMessage;
            private set
            {
                if (SetProperty(ref _errorMessage, value))
                {
                    OnPropertyChanged(nameof(HasError));
                }
            }
        }

        public bool HasError => ErrorMessage.Length > 0;

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(CanChange));
                    UploadCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool CanChange => IsBusy == false;

        public string UploadText
        {
            get
            {
                var chosen = Chosen;
                var what = chosen.Length == 1 ? "Upload" : $"Upload {chosen.Length} materials";
                return _owner.Client?.Uploads.Benefits is null ? what : $"{what} (L${Cost(chosen):N0})";
            }
        }

        public AsyncRelayCommand UploadCommand { get; }

        private MaterialFileRow[] Chosen => [.. Materials.Where(static row => row.IsChosen && row.IsDone == false)];

        private int Cost(IEnumerable<MaterialFileRow> rows) =>
            SurfaceTexturePreparation.Cost(rows.SelectMany(static row => row.Textures).Select(static item => item.Texture), _uploader.Uploaded, _owner.Client?.Uploads.Benefits);

        private bool CanUpload() => IsBusy == false && Chosen is { Length: > 0 } chosen && chosen.All(static row => row.Name.Trim().Length > 0);

        private void Refresh()
        {
            OnPropertyChanged(nameof(UploadText));
            UploadCommand?.RaiseCanExecuteChanged();
        }

        private void PlanTextures()
        {
            var notes = new List<string>(_fileNotes);
            foreach (var row in Materials.Where(static row => row.IsDone == false))
            {
                var (textures, left) = SurfaceTexturePreparation.Plan(row.Surface, AllowLarge);
                row.Textures = [.. textures.Select(static texture => new MaterialFileTexture(texture))];
                notes.AddRange(left);
            }

            Notes = string.Join(" ", notes.Distinct());
        }

        /// <summary>Fills in the small pictures of the row being looked at.</summary>
        private async Task ShowPicturesAsync(MaterialFileRow row)
        {
            try
            {
                foreach (var item in row.Textures.Where(static item => item.Image is null).ToArray())
                {
                    var (width, height) = Fit(item.Texture.Width, item.Texture.Height);
                    var pixels = await Task.Run(() => SurfaceTexturePreparation.Render(item.Texture with { Width = width, Height = height }), _closed.Token).ConfigureAwait(true);
                    if (_closed.IsCancellationRequested || Selected != row)
                    {
                        return;
                    }

                    item.Image = ToBitmap(pixels, width, height);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }

            static (int Width, int Height) Fit(int width, int height)
            {
                var scale = Math.Min(1, PreviewSize / (float)Math.Max(width, height));
                return (Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)));
            }
        }

        private static WriteableBitmap ToBitmap(byte[] rgba, int width, int height)
        {
            var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
            using var target = bitmap.Lock();
            for (var row = 0; row < height; row++)
            {
                Marshal.Copy(rgba, row * width * 4, target.Address + (row * target.RowBytes), width * 4);
            }

            return bitmap;
        }

        private async Task UploadAsync()
        {
            if (_owner.Client is not { } client || _owner.ConfirmAsync is not { } confirm)
            {
                ErrorMessage = "Sign in to Second Life first.";
                return;
            }

            ErrorMessage = string.Empty;
            var rows = Chosen;
            var count = rows.SelectMany(static row => row.Textures).Select(static item => item.Texture.Key).Distinct().Count(key => _uploader.Uploaded.Contains(key) == false);
            var textures = count == 1 ? "1 texture" : $"{count} textures";
            var price = count == 0 ? "This is free." : client.Uploads.Benefits is null ? $"The grid did not say what the {textures} cost." : $"The {textures} cost L${Cost(rows):N0}.";
            var what = rows.Length == 1 ? $"\"{rows[0].Name.Trim()}\"" : $"{rows.Length} materials";
            if (await confirm(rows.Length == 1 ? "Upload this material?" : "Upload these materials?", $"{what} will be put in your inventory. {price}").ConfigureAwait(true) == false)
            {
                return;
            }

            IsBusy = true;
            var before = _uploader.Paid;
            try
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token, _owner.SessionToken);
                foreach (var row in rows)
                {
                    await _uploader.UploadAsync(client, new SurfaceUpload(row.Surface, row.Name, row.DoubleSided, [.. row.Textures.Select(static item => item.Texture)]),
                        null, null, stop.Token).ConfigureAwait(true);
                    row.IsDone = true;
                }

                var paid = _uploader.Paid - before;
                Status = $"{(rows.Length == 1 ? $"\"{rows[0].Name.Trim()}\" is" : $"{rows.Length} materials are")} in the Materials folder of your inventory. {(paid == 0 ? "It was free." : $"It cost L${paid:N0}.")}";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (OperationCanceledException) when (_closed.IsCancellationRequested)
            {
                _owner.AddSystemNotice($"The upload of {FileName} was stopped, as its window was closed.");
            }
            catch (Exception)
            {
                Status = _uploader.Uploaded.Count > 0 ? "Textures already uploaded are kept; trying again does not pay for them twice." : string.Empty;
                throw;
            }
            finally
            {
                IsBusy = false;
                Refresh();
            }
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
        }

        public void Dispose()
        {
            _closed.Cancel();
        }
    }
}
