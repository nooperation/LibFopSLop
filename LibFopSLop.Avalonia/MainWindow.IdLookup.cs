using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Views;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia;

/// <summary>"What is this ID?" and opening what it finds.</summary>
public partial class MainWindow
{
    private void OnIdLookupMenuClick(object? sender, RoutedEventArgs e) => ShowIdLookup(null);

    /// <summary>Opens (or focuses) the window; looks for <paramref name="id"/> at once when there is one.</summary>
    public void ShowIdLookup(Guid? id)
    {
        if (_viewModel is not { IsConnected: true } viewModel)
        {
            return;
        }

        if (OwnedWindows.OfType<IdLookupWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            if (id is { } other)
            {
                existing.LookUp(other);
            }

            return;
        }

        var window = new IdLookupWindow(viewModel, id);
        window.OpenRequested += found => RunInBackground(() => OpenFoundIdAsync(viewModel, found));
        window.Show(this);
    }

    private async Task OpenFoundIdAsync(MainViewModel viewModel, FoundId found)
    {
        switch (found.Action)
        {
            case FoundIdAction.Profile:
                viewModel.RequestResidentProfile(found.Id, found.Name);
                break;
            case FoundIdAction.Group:
                viewModel.RequestGroupInfo(found.Id, found.Name);
                break;
            case FoundIdAction.Details:
                viewModel.RequestObjectInspect([found.Id]);
                break;
            case FoundIdAction.LookAt:
                viewModel.ZoomToObject(found.Id, found.Position);
                break;
            case FoundIdAction.ShowItem:
                await ShowItemInInventoryAsync(found.Id).ConfigureAwait(true);
                break;
            case FoundIdAction.ShowFolder:
                await ShowFolderInInventoryAsync(found.Id).ConfigureAwait(true);
                break;
            case FoundIdAction.Play:
                viewModel.PlayUiSound(found.Id);
                break;
            case FoundIdAction.Place:
                await RemotePlaceWindow.ShowParcelAsync(viewModel, this, found.Id, found.Name).ConfigureAwait(true);
                break;
            case FoundIdAction.Experience:
                viewModel.RequestExperienceProfile(found.Id);
                break;
            case FoundIdAction.View:
                await ViewTextureAsync(viewModel, found.Id).ConfigureAwait(true);
                break;
        }
    }

    private async Task ViewTextureAsync(MainViewModel viewModel, Guid textureId)
    {
        if (viewModel.Client is not { } client || viewModel.RlvPermits(RlvViewerFeature.Texture) == false)
        {
            return;
        }

        var viewer = new ImageViewerWindow("Texture", string.Empty, textureId.ToString("D"));
        viewer.Show(this);
        await viewer.LoadAsync(async () =>
        {
            var image = await viewModel.Textures.GetTextureAsync(client, textureId, viewModel.SessionToken, maximumDimension: 0).ConfigureAwait(true);
            return new ImageViewerLoadResult(image, textureId, Error: image is null ? "The texture could not be loaded." : null);
        }).ConfigureAwait(true);
        viewer.OfferAssetId();
    }
}
