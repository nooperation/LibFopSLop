using System.Collections.Concurrent;
using System.Numerics;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Client.Models;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>An object that shows a model file on this screen only.</summary>
    public sealed record LocalModelUse(Guid ObjectId, string ObjectName, LocalModel Model, int PartIndex, bool UsesFileSize, Guid MeshId)
    {
        /// <summary>Why the last change of the file is not shown.</summary>
        public string? Problem { get; init; }

        public LocalModelPart Part => Model.Parts[PartIndex];

        // A rigged mesh has the size of its bones
        internal Vector3? Size => UsesFileSize && Part.IsRigged == false ? Vector3.Min(Part.Size, new Vector3(ModelBuilder.MaximumPrimSize)) : null;

        public override string ToString() => $"{ObjectName}: {Path.GetFileName(Model.Path)}{(Model.Parts.Count > 1 ? $", {Part.Name}" : string.Empty)}{(Problem is null ? string.Empty : ", not up to date")}";
    }

    /// <summary>
    /// Model files tried on objects before they are uploaded. The object keeps everything it has on the grid; only the scene gets another
    /// shape. The file is read again when it is saved.
    /// </summary>
    public sealed partial class MainViewModel
    {
        // LL_SCULPT_TYPE_MESH, llprimitive.h
        private const byte MeshSculptType = 5;

        private static readonly TimeSpan s_localModelInterval = TimeSpan.FromSeconds(2);

        // Scene objects are also made off the UI thread
        private readonly ConcurrentDictionary<Guid, LocalModelUse> _localModels = new();
        private readonly HashSet<string> _localModelReads = new(StringComparer.OrdinalIgnoreCase);
        private DispatcherTimer? _localModelTimer;

        /// <summary>Raised on the UI thread after a model is put on, taken off or read again.</summary>
        public event EventHandler? LocalModelsChanged;

        public IReadOnlyList<LocalModelUse> LocalModels => [.. _localModels.Values.OrderBy(static use => use.ObjectName, StringComparer.CurrentCultureIgnoreCase)];

        public LocalModelUse? LocalModelOf(Guid objectId) => _localModels.GetValueOrDefault(objectId);

        /// <summary>Reads a file and shows it on an object. Returns what went wrong, or null.</summary>
        public async Task<string?> PutLocalModelAsync(Guid objectId, string objectName, string path)
        {
            try
            {
                var model = await Task.Run(() => LocalModel.Read(path, _sessionLifetime.Token)).ConfigureAwait(true);
                if (objectId == Guid.Empty || Client is null)
                {
                    return "You are not signed in.";
                }

                ShowLocalModel(objectId, objectName, model, 0, usesFileSize: true);
                return null;
            }
            catch (OperationCanceledException)
            {
                return "You are not signed in.";
            }
            catch (Exception exception) when (exception is ModelImportException or IOException or UnauthorizedAccessException)
            {
                return ErrorText.Describe(exception);
            }
        }

        public void ChangeLocalModel(Guid objectId, int partIndex, bool usesFileSize)
        {
            if (_localModels.TryGetValue(objectId, out var use) && (use.PartIndex != partIndex || use.UsesFileSize != usesFileSize)
                && partIndex >= 0 && partIndex < use.Model.Parts.Count)
            {
                ShowLocalModel(objectId, use.ObjectName, use.Model, partIndex, usesFileSize);
            }
        }

        public void RemoveLocalModel(Guid objectId)
        {
            if (_localModels.TryRemove(objectId, out var use))
            {
                ForgetLocalMesh(use.MeshId);
                RefreshSceneObject(objectId);
                RecordLocalModel("Model file taken off an object.", use);
            }
        }

        private void ClearLocalModels()
        {
            foreach (var use in _localModels.Values)
            {
                ForgetLocalMesh(use.MeshId);
            }

            _localModels.Clear();
            _localModelTimer?.Stop();
            LocalModelsChanged?.Invoke(this, EventArgs.Empty);
        }

        private void ShowLocalModel(Guid objectId, string objectName, LocalModel model, int partIndex, bool usesFileSize)
        {
            var old = _localModels.GetValueOrDefault(objectId);
            var use = new LocalModelUse(objectId, objectName, model, partIndex, usesFileSize, LocalMeshRegistry.Shared.Add(model.Parts[partIndex].Asset));
            _localModels[objectId] = use;
            if (old is not null)
            {
                ForgetLocalMesh(old.MeshId);
            }

            RefreshSceneObject(objectId);
            _localModelTimer ??= new DispatcherTimer(s_localModelInterval, DispatcherPriority.Background, (_, _) => _ = CheckLocalModelsAsync());
            _localModelTimer.Start();
            RecordLocalModel("Model file shown on an object.", use);
        }

        /// <summary>Reads the files again that were saved since.</summary>
        public async Task CheckLocalModelsAsync()
        {
            if (_localModels.IsEmpty)
            {
                _localModelTimer?.Stop();
                return;
            }

            foreach (var path in _localModels.Values.Select(static use => use.Model.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
            {
                if (_localModelReads.Add(path) == false)
                {
                    continue;
                }

                try
                {
                    await CheckLocalModelAsync(path).ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                finally
                {
                    _localModelReads.Remove(path);
                }
            }
        }

        private async Task CheckLocalModelAsync(string path)
        {
            LocalModelUse[] Users() => [.. _localModels.Values.Where(use => string.Equals(use.Model.Path, path, StringComparison.OrdinalIgnoreCase))];
            var token = _sessionLifetime.Token;
            var written = await Task.Run(() => File.GetLastWriteTimeUtc(path), token).ConfigureAwait(true);
            if (Users() is not [var first, ..] || written == first.Model.LastWriteUtc)
            {
                return;
            }

            string? problem = null;
            LocalModel? model = null;
            try
            {
                model = await Task.Run(() => LocalModel.Read(path, token), token).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is ModelImportException or IOException or UnauthorizedAccessException)
            {
                // The modelling program may still be writing; the shape stays and the next look tries again
                problem = ErrorText.Describe(exception);
            }

            foreach (var use in Users())
            {
                if (model is null)
                {
                    if (use.Problem != problem)
                    {
                        _localModels[use.ObjectId] = use with { Problem = problem };
                        RecordLocalModel("Model file could not be read again.", _localModels[use.ObjectId]);
                    }

                    continue;
                }

                // The same part by name, since parts are sorted by size
                var part = model.Parts.ToList().FindIndex(part => part.Name == use.Part.Name);
                ShowLocalModel(use.ObjectId, use.ObjectName, model, Math.Max(part, 0), use.UsesFileSize);
            }
        }

        private void ForgetLocalMesh(Guid meshId)
        {
            LocalMeshRegistry.Shared.Remove(meshId);
            _worldGeometryAssets.Forget(meshId);
        }

        private void RefreshSceneObject(Guid objectId)
        {
            if (Client?.Objects.TryGetObservedById(objectId, out var observed) == true)
            {
                HandleRenderObjectChanged(new ObjectChangedEvent(SceneChange.Updated, observed));
            }
        }

        private void RecordLocalModel(string message, LocalModelUse use)
        {
            DiagnosticsHub.Record("local-model", message, new
            {
                use.ObjectId,
                use.ObjectName,
                file = Path.GetFileName(use.Model.Path),
                part = use.Part.Name,
                parts = use.Model.Parts.Count,
                use.Part.Triangles,
                use.Part.Faces,
                use.Part.IsRigged,
                size = use.Size is { } size ? new[] { size.X, size.Y, size.Z } : null,
                use.MeshId,
                use.Problem,
                registered = LocalMeshRegistry.Shared.Count,
            });
            LocalModelsChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
