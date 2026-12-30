using Avalonia.Media.Imaging;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private const int SelfPictureDimension = 256;

        private Guid _selfPictureOf;
        private Bitmap? _selfPicture;

        /// <summary>The own profile picture once it was asked for with <see cref="LoadSelfPictureAsync"/>; null while there is none.</summary>
        public Bitmap? SelfPicture => _selfPictureOf == SelfId ? _selfPicture : null;

        /// <summary>Asked for each time it is about to be seen: it may have been changed elsewhere.</summary>
        public async Task LoadSelfPictureAsync()
        {
            if (IsConnected == false || _session.Client is not { } client || SelfId is var self && self == Guid.Empty)
            {
                return;
            }

            try
            {
                var token = _sessionLifetime.Token;
                var profile = await client.Avatar.GetAgentProfileAsync(self, token).ConfigureAwait(true);
                var picture = profile.SlImageId == Guid.Empty
                    ? null
                    : await Textures.GetTextureAsync(client, profile.SlImageId, token, SelfPictureDimension).ConfigureAwait(true);
                if (self != SelfId || (ReferenceEquals(picture, _selfPicture) && _selfPictureOf == self))
                {
                    return;
                }

                (_selfPictureOf, _selfPicture) = (self, picture);
                OnPropertyChanged(nameof(SelfPicture));
            }
            catch (Exception)
            {
                // The first letter of the name stands there instead
            }
        }
    }
}
