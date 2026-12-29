using System.Globalization;
using System.Numerics;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Client.Models;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One of the four pictures of a material.</summary>
    public sealed class MaterialItemTexture : ObservableObject
    {
        internal const string NoPicture = "no picture";

        private readonly Action<MaterialItemTexture> _changed;
        private Guid _textureId;
        private Bitmap? _image;
        private string _note = NoPicture;

        internal MaterialItemTexture(string label, string hint, Action<MaterialItemTexture> changed)
        {
            Label = label;
            Hint = hint;
            _changed = changed;
            RemoveCommand = new RelayCommand(() => TextureId = Guid.Empty, () => HasTexture);
        }

        public string Label { get; }

        public string Hint { get; }

        public RelayCommand RemoveCommand { get; }

        /// <summary>Empty without a picture.</summary>
        public Guid TextureId
        {
            get => _textureId;
            set
            {
                if (SetProperty(ref _textureId, value))
                {
                    OnPropertyChanged(nameof(HasTexture));
                    RemoveCommand.RaiseCanExecuteChanged();
                    _changed(this);
                }
            }
        }

        public bool HasTexture => _textureId != Guid.Empty;

        public Bitmap? Image { get => _image; internal set => SetProperty(ref _image, value); }

        /// <summary>What there is to say instead of the picture.</summary>
        public string Note { get => _note; internal set => SetProperty(ref _note, value); }
    }

    /// <summary>
    /// A material of the inventory, looked at and changed (<c>LLMaterialEditor</c> opened with an item). Saving stores a new asset
    /// in the item; objects that wear the material keep the asset they have.
    /// </summary>
    public sealed class MaterialItemViewModel : ObservableObject, IDisposable
    {
        private const uint PermissionTransfer = 0x2000;
        private const uint PermissionModify = 0x4000;
        private const uint PermissionCopy = 0x8000;
        private const int MaterialType = 57;
        private const int PictureSize = 128;

        private readonly MainViewModel _owner;
        private readonly CancellationTokenSource _closed = new();
        private InventorySource _source;
        private ObjectItemTarget? _inObject;
        private InventoryItemDetails? _details;
        private Guid _itemId;
        private string _name;
        private string _status = string.Empty;
        private string _errorMessage = string.Empty;
        private Vector3 _baseColor = Vector3.One;
        private Vector3 _glow;
        private float _opacity = 1;
        private float _metallic = 1;
        private float _roughness = 1;
        private float _cutoff = PbrMaterialOverride.DefaultAlphaCutoff;
        private int _alphaMode;
        private bool _doubleSided;
        private bool _isReady;
        private bool _isBusy;
        private bool _isDirty;
        private bool _isFilling;

        public MaterialItemViewModel(MainViewModel owner, Guid itemId, string name, InventorySource source, ObjectItemTarget? inObject = null)
        {
            _owner = owner;
            _inObject = inObject;
            _itemId = itemId;
            _name = name;
            _source = source;
            BaseColorTexture = new MaterialItemTexture("Base colour", "Multiplied with the colour below; its see-through parts follow the choice under Transparency.", OnTextureChanged);
            MetallicTexture = new MaterialItemTexture("Metal, roughness, shade", "Blue is metal, green is roughness, red is the shade in corners.", OnTextureChanged);
            GlowTexture = new MaterialItemTexture("Glow", "Multiplied with the glow colour; with black there is no glow.", OnTextureChanged);
            NormalTexture = new MaterialItemTexture("Normal", "The small bumps of the surface.", OnTextureChanged);
            Textures = [BaseColorTexture, MetallicTexture, GlowTexture, NormalTexture];
            SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanSave, ReportError);
            SaveAsCommand = new AsyncRelayCommand(SaveAsAsync, () => CanSaveAs, ReportError);
        }

        /// <summary>The kinds of transparency, in the order of <see cref="PbrAlphaMode"/>.</summary>
        public static IReadOnlyList<string> AlphaModes { get; } = ["None", "Blended", "Cut out"];

        internal MainViewModel Session => _owner;

        /// <summary>Asks for the name of the copy; null gives up.</summary>
        public Func<string, Task<string?>>? PromptNameAsync { get; set; }

        public Guid ItemId => _itemId;

        public string Name { get => _name; private set => SetProperty(ref _name, value); }

        public MaterialItemTexture BaseColorTexture { get; }

        public MaterialItemTexture MetallicTexture { get; }

        public MaterialItemTexture GlowTexture { get; }

        public MaterialItemTexture NormalTexture { get; }

        public IReadOnlyList<MaterialItemTexture> Textures { get; }

        public AsyncRelayCommand SaveCommand { get; }

        public AsyncRelayCommand SaveAsCommand { get; }

        /// <summary>As it is seen (sRGB); the asset has it linear.</summary>
        public Vector3 BaseColor
        {
            get => _baseColor;
            set
            {
                if (Change(ref _baseColor, Vector3.Clamp(value, Vector3.Zero, Vector3.One), nameof(BaseColor)))
                {
                    OnPropertyChanged(nameof(BaseColorBrush));
                    OnPropertyChanged(nameof(BaseColorText));
                }
            }
        }

        public Vector3 GlowColor
        {
            get => _glow;
            set
            {
                if (Change(ref _glow, Vector3.Clamp(value, Vector3.Zero, Vector3.One), nameof(GlowColor)))
                {
                    OnPropertyChanged(nameof(GlowBrush));
                    OnPropertyChanged(nameof(GlowText));
                }
            }
        }

        public IBrush BaseColorBrush => new SolidColorBrush(ToColor(_baseColor));

        public IBrush GlowBrush => new SolidColorBrush(ToColor(_glow));

        public string BaseColorText => Hex(_baseColor);

        public string GlowText => Hex(_glow);

        public decimal Opacity { get => Shown(_opacity); set => Change(ref _opacity, Unit(value), nameof(Opacity)); }

        public decimal Metallic { get => Shown(_metallic); set => Change(ref _metallic, Unit(value), nameof(Metallic)); }

        public decimal Roughness { get => Shown(_roughness); set => Change(ref _roughness, Unit(value), nameof(Roughness)); }

        public decimal AlphaCutoff { get => Shown(_cutoff); set => Change(ref _cutoff, Unit(value), nameof(AlphaCutoff)); }

        /// <summary>An index in <see cref="AlphaModes"/>.</summary>
        public int AlphaMode
        {
            get => _alphaMode;
            set
            {
                // A list without a selection says -1
                if (value >= 0 && value < AlphaModes.Count && Change(ref _alphaMode, value, nameof(AlphaMode)))
                {
                    OnPropertyChanged(nameof(IsCutOut));
                }
            }
        }

        public bool IsCutOut => _alphaMode == (int)PbrAlphaMode.Mask;

        public bool DoubleSided { get => _doubleSided; set => Change(ref _doubleSided, value, nameof(DoubleSided)); }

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

        public bool HasError => _errorMessage.Length > 0;

        public bool HasUnsavedChanges => _isDirty;

        /// <summary>Whether the content is there and may be changed; a copy may be made of what cannot be.</summary>
        public bool CanEdit => _isReady && _isBusy == false && (MayModify || CanSaveAs);

        public bool CanSave => _isReady && _isBusy == false && MayModify && (_isDirty || NeverSaved);

        /// <summary>The copy has the permissions of the item, so one that cannot be changed gives no copy with changes.</summary>
        public bool CanSaveAs => _isReady && _isBusy == false && Allows(PermissionCopy | PermissionModify)
            && (_inObject is null || _details?.OwnerId == _owner.SelfId);

        private bool MayModify => _inObject is { } target ? target.CanSave : _source == InventorySource.Personal && Allows(PermissionModify);

        private bool NeverSaved => _details is { AssetId: null } || _details?.AssetId == Guid.Empty;

        private bool Allows(uint permissions) =>
            _details is { } details && ((_inObject?.Rights ?? details.OwnerMask ?? 0) & permissions) == permissions;

        /// <summary>The official editor offers only textures that may be copied and passed on, as the material would do both.</summary>
        internal static bool AcceptsTexture(InventoryItem item)
        {
            const uint Needed = PermissionCopy | PermissionTransfer;
            return ((item.OwnerMask ?? 0) & Needed) == Needed;
        }

        public async Task LoadAsync()
        {
            if (_owner.Client is not { } client)
            {
                ErrorMessage = "Sign in to Second Life first.";
                return;
            }

            Status = "Loading…";
            try
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token, _owner.SessionToken);
                _details = _inObject is { } holder
                    ? await holder.FetchAsync(client, stop.Token).ConfigureAwait(true)
                    : await client.Inventory.FetchItemDetailsAsync(_itemId, _source, stop.Token).ConfigureAwait(true);
                Name = _details.Item.Name;
                if (NeverSaved && _inObject is { CanSave: false })
                {
                    throw new InvalidOperationException("The region does not tell what this material is like, as you are not allowed to change it.");
                }

                var material = PbrMaterialOverride.Default;
                if (NeverSaved == false && _details.AssetId != MaterialCodec.BlankAssetId)
                {
                    var json = _inObject is { } inside
                        ? (await client.Objects.GetMaterialAsync(inside.ObjectId, _itemId, stop.Token).ConfigureAwait(true)).Material.GltfJson
                        : _source == InventorySource.Personal
                        ? (await client.Inventory.GetMaterialAsync(_itemId, stop.Token).ConfigureAwait(true)).Material.GltfJson
                        : await _owner.LoadDiagnosticMaterialAssetAsync(_details.AssetId!.Value, stop.Token).ConfigureAwait(true);
                    material = PbrMaterialOverrideCodec.Decode(json);
                }

                Show(material);
                _isReady = true;
                Status = MayModify
                    ? NeverSaved ? "This material is new: plain white until you change and save it." : string.Empty
                    : CanSaveAs ? "This one cannot be changed, but your changes can be saved as a new material." : "You are not allowed to change this material.";
                DiagnosticsHub.Record("material-item", "Loaded.", Snapshot());
            }
            catch (OperationCanceledException) when (_closed.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                Status = string.Empty;
                ReportError(exception);
            }

            RaiseState();
        }

        /// <summary>What the controls show, as the document of an asset.</summary>
        internal PbrMaterialOverride Describe()
        {
            return new PbrMaterialOverride(
                Slot(BaseColorTexture),
                Slot(NormalTexture),
                Slot(MetallicTexture),
                Slot(GlowTexture),
                new Vector4(WorldEnvironment.SrgbToLinear(_baseColor), _opacity),
                _metallic,
                _roughness,
                WorldEnvironment.SrgbToLinear(_glow),
                (PbrAlphaMode)_alphaMode,
                _cutoff,
                _doubleSided);

            // Without the placement of the picture, which materials of the inventory do not have (sanitizeAssetMaterial)
            static PbrTextureBinding Slot(MaterialItemTexture row) =>
                row.HasTexture ? new PbrTextureBinding(PbrTextureState.Texture, row.TextureId) : PbrTextureBinding.Inherit;
        }

        internal void Show(PbrMaterialOverride material)
        {
            _isFilling = true;
            try
            {
                BaseColor = ToSrgb(new Vector3(material.BaseColor.X, material.BaseColor.Y, material.BaseColor.Z));
                Opacity = Shown(material.BaseColor.W);
                Metallic = Shown(material.MetallicFactor);
                Roughness = Shown(material.RoughnessFactor);
                GlowColor = ToSrgb(material.EmissiveColor);
                AlphaMode = (int)material.AlphaMode;
                AlphaCutoff = Shown(material.AlphaCutoff);
                DoubleSided = material.DoubleSided;
                BaseColorTexture.TextureId = IdOf(material.BaseColorTexture);
                MetallicTexture.TextureId = IdOf(material.MetallicRoughnessTexture);
                GlowTexture.TextureId = IdOf(material.EmissiveTexture);
                NormalTexture.TextureId = IdOf(material.NormalTexture);
            }
            finally
            {
                _isFilling = false;
            }

            static Guid IdOf(PbrTextureBinding binding) => binding.State == PbrTextureState.Texture ? binding.TextureId : Guid.Empty;
        }

        /// <summary>Saves and tells whether that worked, for the question when the window closes.</summary>
        public async Task<bool> TrySaveAsync()
        {
            try
            {
                await SaveAsync().ConfigureAwait(true);
                return _isDirty == false;
            }
            catch (Exception exception)
            {
                ReportError(exception);
                return false;
            }
        }

        private Task SaveAsync() => CanSave ? StoreAsync(_itemId) : Task.CompletedTask;

        private async Task SaveAsAsync()
        {
            if (CanSaveAs == false || _owner.Client is not { } client || _details is not { } details || PromptNameAsync is not { } prompt)
            {
                return;
            }

            var name = (await prompt(Name).ConfigureAwait(true))?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                return;
            }

            RequireStorage(client);
            var folder = _source == InventorySource.Personal && _inObject is null
                ? details.Item.ParentId
                : client.Inventory.FindFolderForType(MaterialType)?.Id ?? throw new InvalidOperationException("The inventory has no Materials folder.");
            SetBusy(true);
            try
            {
                // As onSaveAsMsgCallback: a copy of the item first, which takes its permissions along, then the content
                var copy = _inObject is { } holder
                    ? await CopyOutAsync(client, holder.ObjectId, folder, name).ConfigureAwait(true)
                    : await client.Inventory.CopyItemAsync(_itemId, folder, _source, name, _owner.SessionToken).ConfigureAwait(true);
                _inObject = null;
                _owner.InventoryCache.RememberItemInFolder(folder, copy, InventorySource.Personal);
                _itemId = copy.Id;
                _source = InventorySource.Personal;
                _details = await client.Inventory.FetchItemDetailsAsync(copy.Id, _source, _owner.SessionToken).ConfigureAwait(true);
                Name = _details.Item.Name;
                // What the copy does not have yet is lost when the next step fails
                _isDirty = true;
                await StoreAsync(copy.Id).ConfigureAwait(true);
            }
            finally
            {
                SetBusy(false);
            }
        }

        /// <summary>A copy of the item in the object, which keeps its name on the way.</summary>
        private async Task<InventoryItem> CopyOutAsync(SecondLifeClient client, Guid objectId, Guid folder, string name)
        {
            var copy = await client.Objects.CopyInventoryItemAsync(objectId, _itemId, folder, _owner.SessionToken).ConfigureAwait(true);
            return copy.Name == name ? copy : await client.Inventory.UpdateItemMetadataAsync(copy.Id, name, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
        }

        private async Task StoreAsync(Guid itemId)
        {
            if (_owner.Client is not { } client)
            {
                throw new InvalidOperationException("Sign in to Second Life first.");
            }

            RequireStorage(client);
            ErrorMessage = string.Empty;
            Status = $"Saving {Name}…";
            SetBusy(true);
            try
            {
                var json = PbrMaterialOverrideCodec.EncodeAsset(Describe());
                var content = new MaterialAsset(MaterialAsset.CurrentVersion, json);
                Guid asset;
                if (_inObject is { } holder)
                {
                    asset = await client.Objects.SaveMaterialAsync(holder.ObjectId, itemId, content, _owner.SessionToken).ConfigureAwait(true);
                    _isDirty = false;
                    holder.Saved?.Invoke();
                    _details = await holder.FetchAsync(client, _owner.SessionToken).ConfigureAwait(true);
                }
                else
                {
                    asset = await client.Inventory.SaveMaterialAsync(itemId, content, _owner.SessionToken).ConfigureAwait(true);
                    _isDirty = false;
                    _details = await client.Inventory.FetchItemDetailsAsync(itemId, InventorySource.Personal, _owner.SessionToken).ConfigureAwait(true);
                    _owner.InventoryCache.RememberItemInFolder(_details.Item.ParentId, _details.Item, InventorySource.Personal);
                }

                Status = $"Saved {Name}. Objects that already have it keep the earlier look.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                DiagnosticsHub.Record("material-item", "Saved.", new { itemId, asset, json, state = Snapshot() });
            }
            finally
            {
                SetBusy(false);
            }
        }

        private static void RequireStorage(SecondLifeClient client)
        {
            if (client.Inventory.CanSaveMaterials == false)
            {
                throw new InvalidOperationException("This region cannot store materials.");
            }
        }

        private void OnTextureChanged(MaterialItemTexture row)
        {
            MarkChanged();
            _ = ShowPictureAsync(row);
        }

        private async Task ShowPictureAsync(MaterialItemTexture row)
        {
            var id = row.TextureId;
            row.Image = null;
            row.Note = id == Guid.Empty ? MaterialItemTexture.NoPicture : "loading…";
            if (id == Guid.Empty || _owner is not { Client: { } client })
            {
                return;
            }

            Bitmap? image = null;
            try
            {
                image = await _owner.Textures.GetTextureAsync(client, id, _closed.Token, PictureSize).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("material-item", "A picture could not be loaded.", new { id, exception.Message });
            }

            if (row.TextureId == id)
            {
                row.Image = image;
                row.Note = image is null ? "not loaded" : string.Empty;
            }
        }

        private bool Change<T>(ref T field, T value, string property)
        {
            if (SetProperty(ref field, value, property) == false)
            {
                return false;
            }

            MarkChanged();
            return true;
        }

        private void MarkChanged()
        {
            if (_isFilling || _isDirty)
            {
                return;
            }

            _isDirty = true;
            RaiseState();
        }

        private void SetBusy(bool busy)
        {
            _isBusy = busy;
            RaiseState();
        }

        private void RaiseState()
        {
            OnPropertyChanged(nameof(HasUnsavedChanges));
            OnPropertyChanged(nameof(CanEdit));
            SaveCommand.RaiseCanExecuteChanged();
            SaveAsCommand.RaiseCanExecuteChanged();
        }

        private void ReportError(Exception exception)
        {
            Status = string.Empty;
            ErrorMessage = ErrorText.Describe(exception);
            DiagnosticsHub.Record("material-item", "Failed.", new { itemId = _itemId, type = exception.GetType().Name, exception.Message });
            _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
        }

        private object Snapshot() => new
        {
            itemId = _itemId,
            Name,
            source = _source.ToString(),
            inObject = _inObject?.ObjectId,
            assetId = _details?.AssetId,
            color = BaseColorText,
            Opacity,
            Metallic,
            Roughness,
            glow = GlowText,
            alphaMode = ((PbrAlphaMode)_alphaMode).ToString(),
            AlphaCutoff,
            DoubleSided,
            textures = Textures.Select(static row => row.TextureId),
            CanSave,
            CanSaveAs,
        };

        private static decimal Shown(float value) => Math.Round((decimal)Math.Clamp(value, 0, 1), 3);

        private static float Unit(decimal value) => (float)Math.Clamp(value, 0, 1);

        private static string Hex(Vector3 color)
        {
            var shown = ToColor(color);
            return string.Create(CultureInfo.InvariantCulture, $"#{shown.R:X2}{shown.G:X2}{shown.B:X2}");
        }

        private static Color ToColor(Vector3 color) => Color.FromRgb(Channel(color.X), Channel(color.Y), Channel(color.Z));

        private static byte Channel(float value) => (byte)MathF.Round(Math.Clamp(value, 0, 1) * 255);

        internal static Vector3 ToSrgb(Vector3 linear)
        {
            return new Vector3(One(linear.X), One(linear.Y), One(linear.Z));

            static float One(float value)
            {
                value = Math.Clamp(value, 0, 1);
                return value <= 0.0031308f ? value * 12.92f : (1.055f * MathF.Pow(value, 1 / 2.4f)) - 0.055f;
            }
        }

        public void Dispose()
        {
            _closed.Cancel();
        }
    }
}
