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
    private readonly CardStack _cards;
    private readonly PickWriter _writer;
    private readonly Action _close;
    private string _name;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };
    private readonly CancellationTokenSource _closed;
    private AvatarPick? _pick;
    private Bitmap? _picture;
    private string _trouble = string.Empty;
    private bool _isGone;

    public PickPanel(MainViewModel viewModel, CardStack cards, PersonPages people, PlacePages places, Guid owner, Guid id, string name, Action close)
    {
        _viewModel = viewModel;
        _cards = cards;
        _writer = new PickWriter(viewModel, cards);
        _close = close;
        _people = people;
        _places = places;
        _owner = owner;
        _id = id;
        _name = name;
        _closed = CancellationTokenSource.CreateLinkedTokenSource(viewModel.SessionToken);
        Child = PhoneStyle.PageOf("Pick", close, new PageScroller { Content = _list });
        viewModel.OwnPickChanged += OnPickChanged;
        _ = LoadAsync();
    }

    public void Release()
    {
        _viewModel.OwnPickChanged -= OnPickChanged;
        _closed.Cancel();
        _closed.Dispose();
    }

    private void OnPickChanged(Guid id, string? name)
    {
        if (id == _id && name is not null)
        {
            _name = name;
            _isGone = false;
            _ = LoadAsync();
        }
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

        if (_owner == _viewModel.SelfId)
        {
            _list.Children.Add(PhoneStyle.Heading("Your pick"));
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Edit, "Edit the name and the text", string.Empty, () => _writer.Edit(pick)));
            if (_viewModel.PickPlaceHere() is not null)
            {
                _list.Children.Add(PhoneStyle.Row(PhoneIcons.Here, "Move it to where you are", string.Empty, () => AskMove(pick)));
            }

            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Close, "Delete", string.Empty, AskDelete, brush: PhoneStyle.Trouble));
        }
    }

    private void AskMove(AvatarPick pick)
    {
        if (_viewModel.PickPlaceHere() is not { } here)
        {
            return;
        }

        _cards.Show(new PhoneCard(nameof(AskMove), $"Move it to {here.Name}?", "The name, the text and the picture stay as they are.",
        [
            new CardChoice("Move it here", () => _ = MoveAsync(pick, here), isMain: true),
            new CardChoice("Cancel", static () => { }),
        ]));
    }

    private async Task MoveAsync(AvatarPick pick, PickPlace here)
    {
        // Without the parcel here it would keep the one it had
        Guid parcel;
        try
        {
            parcel = await _viewModel.ParcelIdHereAsync().ConfigureAwait(true);
        }
        catch (Exception)
        {
            parcel = Guid.Empty;
        }

        var problem = parcel == Guid.Empty
            ? "It was not moved: the land here is not known."
            : await _viewModel.SaveOwnPickAsync(new AvatarPickDraft(pick.Name, pick.Description, pick.SnapshotId, here.GlobalX, here.GlobalY, here.GlobalZ, pick.Enabled, parcel), pick.PickId).ConfigureAwait(true);
        _viewModel.Announcer.Announce(problem.Length > 0 ? problem : "It is here now.", problem.Length > 0 ? AnnouncementPriority.Assertive : AnnouncementPriority.Polite);
    }

    private void AskDelete() => _cards.Show(new PhoneCard(nameof(AskDelete), $"Delete {_name}?", "Nobody sees it in your profile any more.",
    [
        new CardChoice("Delete", () =>
        {
            _close();
            _ = _viewModel.DeleteOwnPickAsync(_id, _name);
        }, isMain: true),
        new CardChoice("Cancel", static () => { }),
    ]));

    private void Add(Control control)
    {
        control.Margin = new Thickness(16, 4);
        _list.Children.Add(control);
    }
}
