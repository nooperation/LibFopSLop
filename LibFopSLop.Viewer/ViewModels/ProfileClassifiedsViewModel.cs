using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed record ProfileClassifiedRow(Guid ClassifiedId, string Name)
    {
        public string FindText => Name;

        public string AccessibleName => $"Classified ad {Name}";
    }

    /// <summary>What the classified editor starts from. <see cref="IsNew"/> asks for a price.</summary>
    public sealed record ClassifiedEditRequest(
        bool IsNew,
        string Name,
        string Description,
        uint Category,
        bool Moderate,
        bool Renews,
        Guid SnapshotId,
        int Price,
        string Location,
        IReadOnlyList<LoginClassifiedCategory> Categories);

    public sealed record ClassifiedEditResult(string Name, string Description, uint Category, bool Moderate, bool Renews, Guid SnapshotId, int Price, bool MoveHere);

    /// <summary>The classified ads of one resident (LLPanelProfileClassifieds): read, visit, and for one's own publish, edit and delete.</summary>
    public sealed class ProfileClassifiedsViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private readonly Guid _agentId;
        private readonly bool _isSelf;
        private CancellationTokenSource? _loading;
        private ProfileClassifiedRow? _selected;
        private AvatarClassified? _details;
        private Bitmap? _picture;
        private string _summary = "Not read yet.";
        private string _facts = string.Empty;
        private string _location = string.Empty;
        private string _description = string.Empty;
        private string _clicks = string.Empty;
        private string _status = string.Empty;
        private bool _busy;

        public ProfileClassifiedsViewModel(MainViewModel owner, Guid agentId, bool isSelf)
        {
            _owner = owner;
            _agentId = agentId;
            _isSelf = isSelf;
            TeleportCommand = new AsyncRelayCommand(TeleportAsync, () => _details is { SimName.Length: > 0 }, ReportError);
            MapCommand = new AsyncRelayCommand(ShowOnMapAsync, () => _details is { SimName.Length: > 0 }, ReportError);
            NewCommand = new AsyncRelayCommand(PublishAsync, () => _isSelf && _busy == false && Rows.Count < ClassifiedPlace.MostPerPerson, ReportError);
            EditCommand = new AsyncRelayCommand(EditAsync, () => _isSelf && _busy == false && _details is not null, ReportError);
            DeleteCommand = new AsyncRelayCommand(DeleteAsync, () => _isSelf && _busy == false && _details is not null, ReportError);
        }

        public bool IsOwn => _isSelf;
        public ObservableCollection<ProfileClassifiedRow> Rows { get; } = [];

        public AsyncRelayCommand TeleportCommand { get; }
        public AsyncRelayCommand MapCommand { get; }
        public AsyncRelayCommand NewCommand { get; }
        public AsyncRelayCommand EditCommand { get; }
        public AsyncRelayCommand DeleteCommand { get; }

        /// <summary>Asks for an ad's text, picture and price; the window supplies it.</summary>
        public Func<ClassifiedEditRequest, Task<ClassifiedEditResult?>>? AskAsync { get; set; }

        public ProfileClassifiedRow? Selected
        {
            get => _selected;
            set
            {
                if (SetProperty(ref _selected, value))
                {
                    OnPropertyChanged(nameof(SelectedName));
                    OnPropertyChanged(nameof(PictureAlt));
                    _ = LoadSelectedAsync();
                }
            }
        }

        public string SelectedName => Selected?.Name ?? (Rows.Count > 0 ? "Select an ad." : string.Empty);

        public string Summary
        {
            get => _summary;
            private set => SetProperty(ref _summary, value);
        }

        public string Facts
        {
            get => _facts;
            private set => SetProperty(ref _facts, value);
        }

        public string Location
        {
            get => _location;
            private set => SetProperty(ref _location, value);
        }

        public string Description
        {
            get => _description;
            private set => SetProperty(ref _description, value);
        }

        /// <summary>How often the ad was used; only the one who placed it sees that.</summary>
        public string Clicks
        {
            get => _clicks;
            private set
            {
                if (SetProperty(ref _clicks, value))
                {
                    OnPropertyChanged(nameof(HasClicks));
                }
            }
        }

        public bool HasClicks => Clicks.Length > 0;

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        public Bitmap? Picture
        {
            get => _picture;
            private set
            {
                if (SetProperty(ref _picture, value))
                {
                    OnPropertyChanged(nameof(HasPicture));
                }
            }
        }

        public bool HasPicture => Picture is not null;
        public string PictureAlt => $"Picture of the ad {SelectedName}";
        public Guid PictureId => _details?.SnapshotId ?? Guid.Empty;

        public void Detach()
        {
            _loading?.Cancel();
            _loading?.Dispose();
            _loading = null;
        }

        public async Task LoadAsync(Guid select = default)
        {
            if (_owner.Client is not { } client || _busy)
            {
                return;
            }

            SetBusy(true);
            Summary = "Reading the classified ads…";
            try
            {
                var ads = await client.Avatar.GetClassifiedsAsync(_agentId, _owner.SessionToken).ConfigureAwait(true);
                Rows.Clear();
                foreach (var ad in ads.OrderBy(static ad => ad.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    Rows.Add(new ProfileClassifiedRow(ad.ClassifiedId, ad.Name));
                }

                Summary = Rows.Count switch
                {
                    0 => "No classified ads.",
                    1 => "1 classified ad.",
                    var count => $"{count} classified ads.",
                };
                Selected = Rows.FirstOrDefault(row => row.ClassifiedId == select) ?? Rows.FirstOrDefault();
                OnPropertyChanged(nameof(SelectedName));
                DiagnosticsHub.Record("classified", "Classified ads read.", new { agentId = _agentId, ads = Rows.ToArray() });
            }
            catch (Exception exception)
            {
                Summary = $"The classified ads could not be read: {ErrorText.Describe(exception)}";
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async Task LoadSelectedAsync()
        {
            Detach();
            _details = null;
            Picture = null;
            Facts = Location = Description = Clicks = Status = string.Empty;
            RaiseCommands();
            if (Selected is not { } row || _owner.Client is not { } client)
            {
                return;
            }

            var loading = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
            _loading = loading;
            var token = loading.Token;
            Status = "Reading the ad…";
            try
            {
                var details = await client.Avatar.GetClassifiedAsync(row.ClassifiedId, token).ConfigureAwait(true);
                token.ThrowIfCancellationRequested();
                _details = details;
                Facts = ClassifiedPlace.Facts(details, client.Agent.ClassifiedCategories)
                    + (_isSelf ? (ClassifiedPlace.RenewsItself(details.Flags) ? ", renews itself every week" : ", does not renew itself") : string.Empty);
                Location = ClassifiedPlace.Location(details);
                Description = details.Description;
                Status = string.Empty;
                RaiseCommands();
                DiagnosticsHub.Record("classified", "Classified ad read.", details);
                _owner.CountClassifiedClick(details, "profile", fromSearch: false);
                if (details.SnapshotId != Guid.Empty)
                {
                    try
                    {
                        Picture = await _owner.Textures.GetTextureAsync(client, details.SnapshotId, token).ConfigureAwait(true);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        Status = $"The picture could not be loaded: {ErrorText.Describe(exception)}";
                    }
                }

                if (_isSelf)
                {
                    await LoadClicksAsync(client, row.ClassifiedId, token).ConfigureAwait(true);
                }
            }
            catch (OperationCanceledException)
            {
                // Another ad was chosen, or the window closed
            }
            catch (Exception exception)
            {
                Status = ErrorText.Describe(exception);
            }
        }

        private async Task LoadClicksAsync(SecondLifeClient client, Guid classifiedId, CancellationToken token)
        {
            try
            {
                var stats = await client.Avatar.GetClassifiedStatsAsync(classifiedId, token).ConfigureAwait(true);
                Clicks = $"Used by others: {stats.TeleportClicks + stats.SearchTeleportClicks:N0} teleports, {stats.MapClicks + stats.SearchMapClicks:N0} on the map, {stats.ProfileClicks + stats.SearchProfileClicks:N0} looks.";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("classified", "The ad's clicks could not be read.", new { classifiedId, error = ErrorText.Describe(exception) });
            }
        }

        private async Task TeleportAsync()
        {
            if (_details is not { } details)
            {
                return;
            }

            Status = $"Teleporting to {details.SimName}…";
            await _owner.TeleportToClassifiedAsync(details, fromSearch: false).ConfigureAwait(true);
            Status = string.Empty;
        }

        private Task ShowOnMapAsync()
        {
            if (_details is { } details)
            {
                _owner.ShowClassifiedOnMap(details, fromSearch: false);
            }

            return Task.CompletedTask;
        }

        private async Task PublishAsync()
        {
            if (_owner.Client is not { } client || AskAsync is not { } ask || _owner.ConfirmAsync is not { } confirm)
            {
                return;
            }

            if (_owner.PickPlaceHere() is not { } place)
            {
                Status = "An ad is made of the place you are at, and that is not known now.";
                return;
            }

            if (_owner.Balance is { } balance && balance < ClassifiedPlace.LowestPrice)
            {
                Status = $"An ad costs at least L${ClassifiedPlace.LowestPrice}, and you have L${balance:N0}.";
                return;
            }

            var categories = client.Agent.ClassifiedCategories;
            if (await ask(new ClassifiedEditRequest(
                    true,
                    place.Name,
                    place.Description,
                    categories.Count > 0 ? (uint)categories[0].CategoryId : 1,
                    false,
                    false,
                    place.SnapshotId,
                    ClassifiedPlace.LowestPrice,
                    place.Name,
                    categories)).ConfigureAwait(true) is not { } text)
            {
                return;
            }

            var weekly = text.Renews ? " It renews itself, so that is paid again every week until you change or delete the ad." : string.Empty;
            if (await confirm($"Publish {text.Name} for L${text.Price:N0}?", $"The ad runs for one week. The price is not paid back.{weekly}").ConfigureAwait(true) == false)
            {
                return;
            }

            // Asking and confirming took time; the ad leads to where the avatar is now
            if (_owner.PickPlaceHere() is not { } here)
            {
                Status = "The place you are at is not known now. Nothing was paid.";
                return;
            }

            await SaveAsync(client, null, Draft(text, here.GlobalX, here.GlobalY, here.GlobalZ, Guid.Empty, text.Price)).ConfigureAwait(true);
        }

        private async Task EditAsync()
        {
            if (_owner.Client is not { } client || AskAsync is not { } ask || _details is not { } details)
            {
                return;
            }

            if (await ask(new ClassifiedEditRequest(
                    false,
                    details.Name,
                    details.Description,
                    details.Category,
                    ClassifiedPlace.IsModerate(details.Flags),
                    ClassifiedPlace.RenewsItself(details.Flags),
                    details.SnapshotId,
                    details.PriceForListing,
                    ClassifiedPlace.Location(details),
                    client.Agent.ClassifiedCategories)).ConfigureAwait(true) is not { } text)
            {
                return;
            }

            var (x, y, z, parcel) = (details.PositionX, details.PositionY, details.PositionZ, details.ParcelId);
            if (text.MoveHere)
            {
                if (_owner.PickPlaceHere() is not { } here)
                {
                    Status = "The place you are at is not known now. Nothing was changed.";
                    return;
                }

                (x, y, z, parcel) = (here.GlobalX, here.GlobalY, here.GlobalZ, Guid.Empty);
            }

            await SaveAsync(client, details.ClassifiedId, Draft(text, x, y, z, parcel, details.PriceForListing)).ConfigureAwait(true);
        }

        private static ClassifiedDraft Draft(ClassifiedEditResult text, double x, double y, double z, Guid parcelId, int price) =>
            new(text.Category, text.Name, text.Description, parcelId, text.SnapshotId, x, y, z, ClassifiedPlace.Flags(text.Moderate, text.Renews), price);

        private async Task SaveAsync(SecondLifeClient client, Guid? classifiedId, ClassifiedDraft draft)
        {
            SetBusy(true);
            Status = classifiedId is null ? "Publishing the ad…" : "Saving the ad…";
            AvatarClassified saved;
            try
            {
                // The id is known before the grid answers, so an ad without an answer can still be found
                var id = classifiedId ?? Guid.NewGuid();
                DiagnosticsHub.Record("classified", "Classified ad sent.", new { id, isNew = classifiedId is null, draft });
                saved = await client.Avatar.SaveClassifiedAsync(draft, id, _owner.SessionToken).ConfigureAwait(true);
                DiagnosticsHub.Record("classified", "Classified ad saved.", saved);
            }
            catch (Exception exception)
            {
                Status = classifiedId is null
                    ? $"The grid did not confirm the ad: {ErrorText.Describe(exception)} Look at your balance and reload the profile before you try again, or it may be paid twice."
                    : $"The grid did not confirm the change: {ErrorText.Describe(exception)}";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Assertive);
                return;
            }
            finally
            {
                SetBusy(false);
            }

            await LoadAsync(saved.ClassifiedId).ConfigureAwait(true);
            Status = classifiedId is null ? $"{saved.Name} is published." : $"{saved.Name} is saved.";
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
        }

        private async Task DeleteAsync()
        {
            if (_owner.Client is not { } client || _owner.ConfirmAsync is not { } confirm || Selected is not { } row)
            {
                return;
            }

            if (await confirm($"Delete the ad {row.Name}?", "What was paid for it is not paid back.").ConfigureAwait(true) == false)
            {
                return;
            }

            SetBusy(true);
            try
            {
                await client.Avatar.DeleteClassifiedAsync(row.ClassifiedId, _owner.SessionToken).ConfigureAwait(true);
            }
            finally
            {
                SetBusy(false);
            }

            Rows.Remove(row);
            Selected = Rows.FirstOrDefault();
            Summary = Rows.Count == 0 ? "No classified ads." : $"{Rows.Count} left.";
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            RaiseCommands();
        }

        private void RaiseCommands()
        {
            TeleportCommand.RaiseCanExecuteChanged();
            MapCommand.RaiseCanExecuteChanged();
            NewCommand.RaiseCanExecuteChanged();
            EditCommand.RaiseCanExecuteChanged();
            DeleteCommand.RaiseCanExecuteChanged();
        }

        private void ReportError(Exception exception)
        {
            Status = ErrorText.Describe(exception);
            _owner.Announcer.Announce(Status, AnnouncementPriority.Assertive);
        }
    }
}
