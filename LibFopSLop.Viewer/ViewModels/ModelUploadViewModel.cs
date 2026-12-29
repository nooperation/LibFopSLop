using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Client.Models;

namespace LibFopSLop.Avalonia.ViewModels;

/// <summary>
/// The mesh upload window (LLFloaterModelPreview): reads a model file, makes its levels of detail and physics shape, asks
/// the simulator for weights and price, and uploads what was priced once the user agrees to pay.
/// </summary>
public sealed class ModelUploadViewModel : ObservableObject
{
    private static readonly TimeSpan s_rebuildDelay = TimeSpan.FromMilliseconds(250);

    private readonly MainViewModel _owner;
    private readonly CancellationTokenSource _closed = new();
    private readonly IReadOnlyList<ModelLevelFileViewModel> _levelFiles;
    private readonly List<string> _levelNotes = [];
    private CancellationTokenSource? _building;
    private ImportedModel? _source;
    private BuiltModel? _built;
    private ModelUploadQuote? _quote;
    private string _filePath = string.Empty;
    private string _name = string.Empty;
    private decimal _scale = 1;
    private decimal _mediumPercent = 33;
    private decimal _lowPercent = 11;
    private decimal _lowestPercent = 4;
    private int _physicsIndex;
    private bool _includeTextures;
    private bool _showTextures = true;
    private bool _includeSkin = true;
    private bool _includeJointPositions;
    private bool _lockScale;
    private IReadOnlyDictionary<int, ModelPreviewTexture> _textures = new Dictionary<int, ModelPreviewTexture>();
    private int _viewIndex;
    private string _status = "Choose a model file.";
    private string _errorMessage = string.Empty;
    private string _notes = string.Empty;
    private string _rights = string.Empty;
    private bool _mayUpload;
    private bool _isBusy;

    public ModelUploadViewModel(MainViewModel owner)
    {
        _owner = owner;
        MediumFile = LevelFile("medium level", ModelBuilder.MediumEnding);
        LowFile = LevelFile("low level", ModelBuilder.LowEnding);
        LowestFile = LevelFile("lowest level", ModelBuilder.LowestEnding);
        PhysicsFile = LevelFile("physics shape", ModelBuilder.PhysicsEnding);
        _levelFiles = [MediumFile, LowFile, LowestFile, PhysicsFile];
        BrowseCommand = new AsyncRelayCommand(BrowseAsync, () => IsBusy == false, ReportError);
        QuoteCommand = new AsyncRelayCommand(QuoteAsync, () => IsBusy == false && _built is not null, ReportError);
        UploadCommand = new AsyncRelayCommand(UploadAsync, () => IsBusy == false && _quote is not null && _mayUpload, ReportError);

        ModelLevelFileViewModel LevelFile(string label, string ending)
        {
            return new ModelLevelFileViewModel(label, ending, () => IsBusy == false && _source is not null, ChooseLevelFileAsync, RemoveLevelFile, ReportError);
        }
    }

    /// <summary>The preview has something else to show.</summary>
    public event EventHandler? PreviewChanged;

    public IReadOnlyList<string> PhysicsKinds { get; } =
    [
        "One convex shape around each part", "Box", "A convex shape around every separate piece", "Triangles of the lowest level", "Triangles of the low level",
        "Triangles of the medium level", "Triangles of the high level", "Your own file: its triangles", "Your own file: a convex shape around every piece",
    ];

    public IReadOnlyList<string> Views { get; } = ["High", "Medium", "Low", "Lowest", "Physics shape"];

    public AsyncRelayCommand BrowseCommand { get; }
    public AsyncRelayCommand QuoteCommand { get; }
    public AsyncRelayCommand UploadCommand { get; }

    public ModelLevelFileViewModel MediumFile { get; }
    public ModelLevelFileViewModel LowFile { get; }
    public ModelLevelFileViewModel LowestFile { get; }
    public ModelLevelFileViewModel PhysicsFile { get; }

    /// <summary>Assigned by the window; takes the picker's title and returns a file path chosen with the platform picker.</summary>
    public Func<string, Task<string?>>? BrowseRequested { get; set; }

    public BuiltModel? Built => _built;

    public string FileName => _filePath.Length == 0 ? "(no file chosen)" : Path.GetFileName(_filePath);

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value))
            {
                ForgetQuote();
            }
        }
    }

    public decimal Scale
    {
        get => _scale;
        set => SetOption(ref _scale, Math.Clamp(value, 0.001m, 1000m), nameof(Scale));
    }

    public decimal MediumPercent
    {
        get => _mediumPercent;
        set => SetOption(ref _mediumPercent, Math.Clamp(value, 0, 100), nameof(MediumPercent));
    }

    public decimal LowPercent
    {
        get => _lowPercent;
        set => SetOption(ref _lowPercent, Math.Clamp(value, 0, 100), nameof(LowPercent));
    }

    public decimal LowestPercent
    {
        get => _lowestPercent;
        set => SetOption(ref _lowestPercent, Math.Clamp(value, 0, 100), nameof(LowestPercent));
    }

    public int PhysicsIndex
    {
        get => _physicsIndex;
        set => SetOption(ref _physicsIndex, Math.Clamp(value, 0, PhysicsKinds.Count - 1), nameof(PhysicsIndex));
    }

    /// <summary>The file binds shapes to bones an avatar has.</summary>
    public bool IsRigged => _source?.Meshes.Any(static mesh => mesh.Skin is not null) == true;

    public string BonesText
    {
        get
        {
            var joints = _source?.Meshes.SelectMany(static mesh => mesh.Skin?.Joints ?? []).Select(static joint => joint.Name).Distinct().Count() ?? 0;
            return $"Rigged to {joints:N0} {(joints == 1 ? "bone" : "bones")} of the avatar";
        }
    }

    /// <summary>upload_skin, on for a rigged model as in the official viewer.</summary>
    public bool IncludeSkin
    {
        get => _includeSkin;
        set
        {
            SetOption(ref _includeSkin, value, nameof(IncludeSkin));
            if (value == false)
            {
                IncludeJointPositions = false;
            }
        }
    }

    public bool IncludeJointPositions
    {
        get => _includeJointPositions;
        set
        {
            SetOption(ref _includeJointPositions, value, nameof(IncludeJointPositions));
            if (value == false)
            {
                LockScale = false;
            }
        }
    }

    public bool LockScale
    {
        get => _lockScale;
        set => SetOption(ref _lockScale, value, nameof(LockScale));
    }

    /// <summary>The pictures the preview shows, by material; none while they are switched off.</summary>
    public IReadOnlyDictionary<int, ModelPreviewTexture>? PreviewTextures => _showTextures ? _textures : null;

    /// <summary>Only about the preview; <see cref="IncludeTextures"/> decides what is uploaded.</summary>
    public bool ShowTextures
    {
        get => _showTextures;
        set
        {
            if (SetProperty(ref _showTextures, value))
            {
                PreviewChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Off by default, as in the official viewer: each texture costs its own upload price.</summary>
    public bool IncludeTextures
    {
        get => _includeTextures;
        set
        {
            if (SetProperty(ref _includeTextures, value))
            {
                ForgetQuote();
            }
        }
    }

    public int ViewIndex
    {
        get => _viewIndex;
        set
        {
            if (SetProperty(ref _viewIndex, Math.Clamp(value, 0, Views.Count - 1)))
            {
                PreviewChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public string TrianglesText => _built is null
        ? string.Empty
        : $"Triangles: high {_built.Triangles[0]:N0}, medium {_built.Triangles[1]:N0}, low {_built.Triangles[2]:N0}, lowest {_built.Triangles[3]:N0}";

    public string SizeText
    {
        get
        {
            if (_built is null)
            {
                return string.Empty;
            }

            var text = $"Size: {_built.Size.X:0.##} x {_built.Size.Y:0.##} x {_built.Size.Z:0.##} m, {_built.Instances.Count:N0} {(_built.Instances.Count == 1 ? "part" : "parts")}";
            return IsTooLarge ? text + $". A part may be at most {ModelBuilder.MaximumPrimSize:0} m; make the model smaller." : text;
        }
    }

    public string QuoteText => _quote is null
        ? "Weights and fee are not worked out yet."
        : $"Upload fee: L${_quote.Price:N0}. Land impact: {Math.Max(1, Math.Round(_quote.LandImpact, MidpointRounding.AwayFromZero)):N0} "
            + $"(download {_quote.DownloadWeight:0.00}, physics {_quote.PhysicsWeight:0.00}, server {_quote.ServerWeight:0.00}). Mesh data: {_quote.MeshBytes:N0} bytes.";

    /// <summary>What the grid says about this account's right to upload meshes.</summary>
    public string Rights
    {
        get => _rights;
        private set
        {
            if (SetProperty(ref _rights, value))
            {
                OnPropertyChanged(nameof(HasRightsNote));
            }
        }
    }

    public bool HasRightsNote => _rights.Length > 0;

    public string Notes
    {
        get => _notes;
        private set
        {
            if (SetProperty(ref _notes, value))
            {
                OnPropertyChanged(nameof(HasNotes));
            }
        }
    }

    public bool HasNotes => _notes.Length > 0;

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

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

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                RaiseCommands();
            }
        }
    }

    public bool IsIdle => _isBusy == false;

    private bool UsesPhysicsFile => (ModelPhysicsKind)PhysicsIndex is ModelPhysicsKind.FileTriangles or ModelPhysicsKind.FileHulls;

    private bool IsTooLarge => _built is not null && _built.LargestSide > ModelBuilder.MaximumPrimSize;

    /// <summary>Asks the grid whether this account may upload meshes; the official viewer does so when its window opens.</summary>
    public async Task CheckRightsAsync()
    {
        try
        {
            if (_owner.Client is not { } client)
            {
                return;
            }

            var permission = await client.Uploads.GetMeshUploadPermissionAsync(_closed.Token).ConfigureAwait(true);
            // An empty answer counts as yes (llfloatermodelpreview.cpp:2061).
            _mayUpload = permission.Allowed || permission.Status.Length == 0;
            Rights = _mayUpload
                ? string.Empty
                : "The grid says this account may not upload mesh models. Second Life asks for payment information on file and a short tutorial on intellectual property first, both on its website. You can still prepare a model and see its weights and fee.";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            Rights = "The right to upload mesh models could not be checked: " + ErrorText.Describe(exception);
        }

        RaiseCommands();
    }

    public async Task LoadAsync(string path)
    {
        ErrorMessage = string.Empty;
        IsBusy = true;
        Status = $"Reading {Path.GetFileName(path)}…";
        try
        {
            // Opening the file again after changing it in a modelling program keeps the files chosen for its levels.
            var again = string.Equals(path, _filePath, StringComparison.OrdinalIgnoreCase);
            var paths = _levelFiles.Select(level => again ? level.Path : FindBeside(path, level.Ending) ?? string.Empty).ToArray();
            var (source, textures, levels) = await Task.Run(() =>
            {
                var model = ModelImporter.Load(path);
                return (model, ModelPreviewTexture.Load(model, _closed.Token), paths.Select(TryLoad).ToArray());
            }, _closed.Token).ConfigureAwait(true);
            _source = source;
            if (again == false)
            {
                // A new model starts with the official choices: bones yes, moved joints no.
                SetProperty(ref _includeSkin, true, nameof(IncludeSkin));
                SetProperty(ref _includeJointPositions, false, nameof(IncludeJointPositions));
                SetProperty(ref _lockScale, false, nameof(LockScale));
            }

            OnPropertyChanged(nameof(IsRigged));
            OnPropertyChanged(nameof(BonesText));
            _textures = textures;
            _levelNotes.Clear();
            for (var index = 0; index < _levelFiles.Count; index++)
            {
                var (model, error) = levels[index];
                var level = _levelFiles[index];
                level.Set(model is null ? string.Empty : paths[index], model);
                if (error is not null)
                {
                    _levelNotes.Add($"{Path.GetFileName(paths[index])}, the file for the {level.Label}, could not be opened: {error}");
                }
                else if (model is not null && again == false)
                {
                    _levelNotes.Add($"{Path.GetFileName(paths[index])} was found beside the model and is used for the {level.Label}.");
                }
            }

            if (PhysicsFile.HasFile && UsesPhysicsFile == false && again == false)
            {
                SetProperty(ref _physicsIndex, (int)ModelPhysicsKind.FileTriangles, nameof(PhysicsIndex));
            }
            else if (PhysicsFile.HasFile == false && UsesPhysicsFile)
            {
                SetProperty(ref _physicsIndex, (int)ModelPhysicsKind.ConvexHull, nameof(PhysicsIndex));
            }

            _filePath = path;
            OnPropertyChanged(nameof(FileName));
            Name = Path.GetFileNameWithoutExtension(path);
            ShowNotes([]);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            // The model that was open before stays.
            ErrorMessage = ErrorText.Describe(exception);
            Status = "The file could not be opened.";
            return;
        }
        finally
        {
            IsBusy = false;
        }

        await RebuildAsync(TimeSpan.Zero).ConfigureAwait(true);
    }

    public void Close()
    {
        _closed.Cancel();
    }

    internal object Describe()
    {
        return new
        {
            file = FileName,
            name = Name,
            status = Status,
            error = ErrorMessage,
            notes = Notes,
            rights = Rights,
            mayUpload = _mayUpload,
            busy = IsBusy,
            files = _levelFiles.Where(static level => level.HasFile).ToDictionary(static level => level.Label, static level => level.FileName),
            physics = PhysicsKinds[PhysicsIndex],
            bones = IsRigged ? BonesText : null,
            skin = IsRigged && IncludeSkin,
            jointPositions = IncludeJointPositions,
            lockScale = LockScale,
            previewTextures = PreviewTextures?.Count ?? 0,
            triangles = _built?.Triangles,
            parts = _built?.Instances.Count,
            size = _built is null ? null : new[] { _built.Size.X, _built.Size.Y, _built.Size.Z },
            price = _quote?.Price,
            landImpact = _quote?.LandImpact,
            textures = _quote?.Upload.Textures.Select(static texture => new { texture.Name, texture.Width, texture.Height, bytes = texture.Jpeg2000.Length }),
        };
    }

    private async Task BrowseAsync()
    {
        if (BrowseRequested is not null && await BrowseRequested("Choose a model file").ConfigureAwait(true) is { Length: > 0 } path)
        {
            await LoadAsync(path).ConfigureAwait(true);
        }
    }

    private async Task ChooseLevelFileAsync(ModelLevelFileViewModel level)
    {
        if (BrowseRequested is not null && await BrowseRequested($"Choose a file for the {level.Label}").ConfigureAwait(true) is { Length: > 0 } path)
        {
            await LoadLevelAsync(level, path).ConfigureAwait(true);
        }
    }

    internal async Task LoadLevelAsync(ModelLevelFileViewModel level, string path)
    {
        if (_source is null)
        {
            ErrorMessage = "Choose the model itself first.";
            return;
        }

        ErrorMessage = string.Empty;
        IsBusy = true;
        Status = $"Reading {Path.GetFileName(path)}…";
        try
        {
            var model = await Task.Run(() => ModelImporter.Load(path), _closed.Token).ConfigureAwait(true);
            level.Set(path, model);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            // What was used for the level before stays.
            ErrorMessage = ErrorText.Describe(exception);
            Status = "The file could not be opened.";
            return;
        }
        finally
        {
            IsBusy = false;
        }

        _levelNotes.Clear();
        if (ReferenceEquals(level, PhysicsFile) && UsesPhysicsFile == false)
        {
            SetProperty(ref _physicsIndex, (int)ModelPhysicsKind.FileTriangles, nameof(PhysicsIndex));
        }

        await RebuildAsync(TimeSpan.Zero).ConfigureAwait(true);
    }

    private void RemoveLevelFile(ModelLevelFileViewModel level)
    {
        level.Set(string.Empty, null);
        _levelNotes.Clear();
        if (ReferenceEquals(level, PhysicsFile) && UsesPhysicsFile)
        {
            SetProperty(ref _physicsIndex, (int)ModelPhysicsKind.ConvexHull, nameof(PhysicsIndex));
        }

        _ = RebuildAsync(TimeSpan.Zero);
    }

    /// <summary>The file for a level that lies next to the model: house_LOD1.dae for house.dae.</summary>
    private static string? FindBeside(string path, string ending)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(path);
        name = name.EndsWith("_LOD3", StringComparison.OrdinalIgnoreCase) ? name[..^5] : name;
        return ModelImporter.Extensions
            .OrderByDescending(extension => string.Equals(extension, Path.GetExtension(path), StringComparison.OrdinalIgnoreCase))
            .Select(extension => Path.Combine(folder, name + ending + extension))
            .FirstOrDefault(File.Exists);
    }

    private static (ImportedModel? Model, string? Error) TryLoad(string path)
    {
        if (path.Length == 0)
        {
            return (null, null);
        }

        try
        {
            return (ModelImporter.Load(path), null);
        }
        catch (Exception exception)
        {
            return (null, ErrorText.Describe(exception));
        }
    }

    private void ShowNotes(IEnumerable<string> textureNotes)
    {
        Notes = string.Join(Environment.NewLine, (_source?.Notes ?? []).Concat(_levelNotes).Concat(_built?.Notes ?? []).Concat(textureNotes));
    }

    private void SetOption<T>(ref T field, T value, string name)
    {
        if (SetProperty(ref field, value, name))
        {
            _ = RebuildAsync(s_rebuildDelay);
        }
    }

    /// <summary>Makes the meshes again with the present options. A newer call replaces one that is still at work.</summary>
    private async Task RebuildAsync(TimeSpan delay)
    {
        ForgetQuote();
        if (_source is not { } source)
        {
            return;
        }

        _building?.Cancel();
        using var building = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        _building = building;
        // Nothing may be priced from the old options meanwhile.
        _built = null;
        RaiseCommands();
        Status = "Making the levels of detail…";
        ErrorMessage = string.Empty;
        try
        {
            await Task.Delay(delay, building.Token).ConfigureAwait(true);
            var options = new ModelBuildOptions
            {
                Scale = (float)Scale,
                MediumShare = (float)MediumPercent / 100f,
                LowShare = (float)LowPercent / 100f,
                LowestShare = (float)LowestPercent / 100f,
                Physics = (ModelPhysicsKind)PhysicsIndex,
                Skin = IncludeSkin,
                JointPositions = IncludeJointPositions,
                LockScale = LockScale,
                MediumFile = MediumFile.Model,
                LowFile = LowFile.Model,
                LowestFile = LowestFile.Model,
                PhysicsFile = PhysicsFile.Model,
            };
            var built = await Task.Run(() => ModelBuilder.Build(source, options, building.Token), building.Token).ConfigureAwait(true);
            building.Token.ThrowIfCancellationRequested();
            _built = built;
            Status = UsesPhysicsFile && PhysicsFile.HasFile == false
                ? "Choose a file for the physics shape."
                : "Ready. Calculate the weights and fee next.";
            ShowNotes([]);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            Status = "The model could not be prepared.";
            ShowNotes([]);
        }
        finally
        {
            if (ReferenceEquals(_building, building))
            {
                _building = null;
            }
        }

        OnPropertyChanged(nameof(TrianglesText));
        OnPropertyChanged(nameof(SizeText));
        PreviewChanged?.Invoke(this, EventArgs.Empty);
        RaiseCommands();
    }

    private async Task QuoteAsync()
    {
        if (_owner.Client is not { } client || _source is not { } source || _built is not { } built)
        {
            return;
        }

        ErrorMessage = string.Empty;
        if (IsTooLarge)
        {
            ErrorMessage = SizeText;
            return;
        }

        if (UsesPhysicsFile && PhysicsFile.HasFile == false)
        {
            ErrorMessage = "Choose a file for the physics shape, or another kind of physics shape.";
            return;
        }

        ForgetQuote();
        IsBusy = true;
        try
        {
            IReadOnlyList<ModelInstance> instances = built.Instances;
            IReadOnlyList<ModelTexture> textures = [];
            if (IncludeTextures)
            {
                Status = "Preparing the textures…";
                (instances, textures, var notes) = await Task.Run(() => ModelTexturePreparation.Prepare(source, built, _closed.Token), _closed.Token).ConfigureAwait(true);
                ShowNotes(notes);
            }

            Status = "Asking the region for weights and fee…";
            var name = BulkUploadPlanner.SanitizeAssetName(Name);
            var upload = new ModelUpload(name.Length == 0 ? "Mesh" : name, built.Meshes, instances, textures)
            {
                Permissions = _owner.GetPermissionDefaults(PermissionDefaultsCategory.Uploads).ToUploadPermissions(),
            };
            var quote = await client.Uploads.GetModelQuoteAsync(upload, _closed.Token).ConfigureAwait(true);
            // The options can change while the region works; that answer is about another model.
            if (ReferenceEquals(_built, built) == false)
            {
                Status = "The model changed meanwhile. Calculate again.";
                return;
            }

            _quote = quote;
            Status = "Weights and fee are ready.";
            DiagnosticsHub.Record("upload", "Model priced.", Describe());
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            Status = "The region did not give a price.";
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(QuoteText));
        }
    }

    private async Task UploadAsync()
    {
        if (_owner.Client is not { } client || _owner.ConfirmAsync is null || _quote is not { } quote || _mayUpload == false)
        {
            return;
        }

        var confirmed = await _owner.ConfirmAsync(
            "Upload model?",
            $"Upload \"{quote.Upload.Name}\" for L${quote.Price:N0}?\n\nThe fee is charged by Second Life and is not paid back.").ConfigureAwait(true);
        // The model may have been changed while the question was open.
        if (confirmed == false || ReferenceEquals(_quote, quote) == false)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = string.Empty;
        Status = "Uploading…";
        // A price is good for one upload.
        _quote = null;
        OnPropertyChanged(nameof(QuoteText));
        try
        {
            // Closing the window does not stop an upload that is being paid for.
            var uploaded = await client.Uploads.UploadModelAsync(quote, _owner.SessionToken).ConfigureAwait(true);
            Status = $"Uploaded {quote.Upload.Name} for L${uploaded.Price:N0}. It is in your Objects folder.";
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            DiagnosticsHub.Record("upload", "Model uploaded.", new { quote.Upload.Name, uploaded.Price, uploaded.ItemId });
        }
        catch (Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            Status = "The upload failed. Look in your inventory and your L$ balance before you try again.";
            _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            DiagnosticsHub.Record("upload", "Model upload failed.", new { quote.Upload.Name, error = exception.Message });
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ForgetQuote()
    {
        if (_quote is not null)
        {
            _quote = null;
            OnPropertyChanged(nameof(QuoteText));
        }

        RaiseCommands();
    }

    private void RaiseCommands()
    {
        BrowseCommand.RaiseCanExecuteChanged();
        QuoteCommand.RaiseCanExecuteChanged();
        UploadCommand.RaiseCanExecuteChanged();
        foreach (var level in _levelFiles)
        {
            level.RaiseCommands();
        }
    }

    private void ReportError(Exception exception)
    {
        ErrorMessage = ErrorText.Describe(exception);
    }
}
