using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Phone;

/// <summary>The 3D world with what belongs over it. Made when it is opened and thrown away after, with all its memory.</summary>
internal sealed class WorldLayer : Panel
{
    // For an object to tell its name and its price; its menu comes without them after that
    private static readonly TimeSpan s_patience = TimeSpan.FromMilliseconds(600);

    private WorldViewport.WorldObjectContextRequest? _asked;

    public WorldLayer(MainViewModel viewModel, CardStack cards, PersonPages pages)
    {
        World = new WorldView
        {
            DataContext = viewModel,
            UsesTouchGestures = true,
            // The mark over the heads of those in voice, which moves while they talk
            VoiceIndicators = viewModel.VoiceIndicators,
            ShowVoiceDots = viewModel.VoiceVisualizerEnabled,
        };
        Children.Add(World);
        var failure = PhoneStyle.Text();
        failure.HorizontalAlignment = HorizontalAlignment.Center;
        failure.Margin = new Thickness(24);
        failure.Bind(IsVisibleProperty, new Binding(nameof(WorldView.HasInitializationError)) { Source = World });
        failure.Bind(TextBlock.TextProperty, new Binding(nameof(WorldView.FailureDetail)) { Source = World });
        Children.Add(failure);
        Children.Add(new ArrivalCover(viewModel));

        World.ObjectTouchRequested += (_, request) => _ = viewModel.TouchObjectAsync(request.ObjectId, viewModel.ResolveObjectDisplayName(request.ObjectId), new TouchSurfaceInfo(
            new Vector3(request.UvCoordinate, 0), new Vector3(request.StCoordinate, 0), request.FaceIndex, Vector3.Zero, Vector3.UnitZ, Vector3.UnitX), announce: false);
        World.ObjectGrabStarted += (_, request) => _ = viewModel.BeginObjectGrabAsync(request.ObjectId, SurfaceOf(request.Surface), request.Spin);
        World.ObjectGrabEnded += (_, _) => _ = viewModel.EndObjectGrabAsync();
        World.WorldNavigateRequested += (_, request) => _ = request.Teleport ? viewModel.TeleportToWorldPointAsync(request.Position) : viewModel.WalkToWorldPointAsync(request.Position);
        World.ObjectContextRequested += (_, request) => _ = ShowMenuAsync(viewModel, cards, pages, request);
    }

    public WorldView World { get; }

    private async Task ShowMenuAsync(MainViewModel viewModel, CardStack cards, PersonPages pages, WorldViewport.WorldObjectContextRequest request)
    {
        _asked = request;
        MainViewModel.ObjectSaleInfo? told = null;
        var isObject = request.IsAvatar == false && request.ObjectId != Guid.Empty;
        if (isObject)
        {
            MainActivity.Buzz();
            told = await viewModel.LookAtObjectAsync(request.ObjectId, s_patience).ConfigureAwait(true);
            if (ReferenceEquals(_asked, request) == false || TopLevel.GetTopLevel(this) is null)
            {
                // Something else was held since, or the world was left
                return;
            }
        }

        if (WorldMenu.For(viewModel, World, request, pages, told) is { } card)
        {
            if (isObject == false)
            {
                MainActivity.Buzz();
            }

            cards.Show(card);
        }
    }

    internal static TouchSurfaceInfo? SurfaceOf(WorldViewport.WorldObjectContextSurface? picked) => picked is { } surface
        ? new TouchSurfaceInfo(new Vector3(surface.UvCoordinate, 0), new Vector3(surface.StCoordinate, 0), surface.FaceIndex, Vector3.Zero, Vector3.UnitZ, Vector3.UnitX)
        : null;
}
