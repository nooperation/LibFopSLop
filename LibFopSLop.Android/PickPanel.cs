using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>A place that somebody recommends in their profile: how it looks, what they say about it, and the way there.</summary>
internal sealed class PickPanel : Decorator, IReleasable
{
    // As wide as the screen of a phone, not the full size of the largest
    private const int PictureSide = 1024;
    private const double HighestPicture = 260;

    private readonly MainViewModel _viewModel;
    private readonly PersonPages _people;
    private readonly PlacePages _places;
    private readonly Guid _owner;
    private readonly Guid _id;
    private readonly string _name;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };
    private readonly CancellationTokenSource _closed;
    private AvatarPick? _pick;
    private Bitmap? _picture;
    private string _trouble = string.Empty;
    private bool _isGone;

    public PickPanel(MainViewModel viewModel, PersonPages people, PlacePages places, Guid owner, Guid id, string name, Action close)
    {
        _viewModel = viewModel;
        _people = people;
        _places = places;
        _owner = owner;
        _id = id;
        _name = name;
        _closed = CancellationTokenSource.CreateLinkedTokenSource(viewModel.SessionToken);
        Child = PhoneStyle.PageOf("Pick", close, new PageScroller { Content = _list });
        _ = LoadAsync();
    }

    public void Release()
    {
        _closed.Cancel();
        _closed.Dispose();
    }

    private async Task LoadAsync()
    {
        _trouble = string.Empty;
        Fill();
        if (_viewModel.Client is not { } client)
        {
            _trouble = "You are not signed in.";
            Fill();
            return;
        }

        try
        {
            _pick = await MainViewModel.LoadPickAsync(client, _owner, _id, _closed.Token).ConfigureAwait(true);
            Fill();
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            _trouble = ErrorText.Describe(exception);
            Fill();
            return;
        }

        _ = CheckRegionAsync(client, _pick.SimName);
        if (_pick.SnapshotId == Guid.Empty || _viewModel.RlvPermits(RlvViewerFeature.Texture) == false)
        {
            return;
        }

        try
        {
            _picture = await _viewModel.Textures.GetTextureAsync(client, _pick.SnapshotId, _closed.Token, PictureSide).ConfigureAwait(true);
            if (_closed.IsCancellationRequested == false)
            {
                Fill();
            }
        }
        catch (Exception)
        {
            // The place can be read about and visited without it
        }
    }

    /// <summary>Picks are kept for years, and their regions often are not.</summary>
    private async Task CheckRegionAsync(SecondLifeClient client, string region)
    {
        if (string.IsNullOrWhiteSpace(region))
        {
            return;
        }

        try
        {
            await client.Map.GetRegionAsync(region, _closed.Token).ConfigureAwait(true);
        }
        catch (MapException exception) when (exception.Code == "MapRegionDoesNotExist")
        {
            _isGone = true;
            if (_closed.IsCancellationRequested == false)
            {
                Fill();
            }
        }
        catch (Exception)
        {
            // Not known: teleporting tells
        }
    }

    private void Fill()
    {
        _list.Children.Clear();
        // Names of picks are long, so not in the one line of the title
        Add(PhoneStyle.Text(_name, size: 20, isBold: true));
        if (_trouble.Length > 0)
        {
            Add(PhoneStyle.Text(_trouble, PhoneStyle.Trouble));
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Place, "Try again", string.Empty, () => _ = LoadAsync()));
            return;
        }

        if (_pick is not { } pick)
        {
            Add(PhoneStyle.Text("Loading…", PhoneStyle.Quiet));
            return;
        }

        if (_picture is not null)
        {
            var look = new Button
            {
                Content = new Border
                {
                    CornerRadius = new CornerRadius(12),
                    ClipToBounds = true,
                    Child = new Image { Source = _picture, Stretch = Stretch.Uniform, MaxHeight = HighestPicture },
                },
                Padding = default,
                BorderThickness = default,
                Background = Brushes.Transparent,
                Margin = new Thickness(16, 4, 16, 12),
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
            };
            AutomationProperties.SetName(look, $"Look at the picture of {_name}");
            look.Click += (_, _) => _people.OpenPicture(pick.SnapshotId, _name);
            _list.Children.Add(look);
        }

        var place = string.IsNullOrWhiteSpace(pick.SimName)
            ? null
            : new LinkedPlace(pick.SimName.Trim(), new Vector3((float)PickPlace.InRegion(pick.PositionX), (float)PickPlace.InRegion(pick.PositionY), (float)pick.PositionZ));
        var where = place is null ? "Its region is not known. It may be gone."
            : _isGone ? $"Its region, {place.Region}, is not on the map any more."
            : $"In {place.Text}";
        Add(PhoneStyle.Text(where, PhoneStyle.Quiet, 14));
        if (place is not null && _isGone == false)
        {
            var go = PhoneStyle.Button("Teleport", () => _places.Go(place), isMain: true);
            go.Margin = new Thickness(16, 4, 16, 8);
            go.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch;
            _list.Children.Add(go);
            foreach (var choice in _places.LookAt(place))
            {
                _list.Children.Add(PhoneStyle.Row(choice.Icon, choice.Label, string.Empty, () => choice.Pressed()));
            }
        }

        if (pick.Description.Trim() is { Length: > 0 } about)
        {
            _list.Children.Add(PhoneStyle.Heading("About it"));
            LinkedText.AddTo(_list, about, _viewModel, _places);
        }
    }

    private void Add(Control control)
    {
        control.Margin = new Thickness(16, 4);
        _list.Children.Add(control);
    }
}
