using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    // Snapshots saved to the inventory and sent by email
    public sealed partial class MainViewModel
    {
        /// <summary>Where the avatar is now, for a picture that is being taken.</summary>
        public SnapshotPlace DescribeSnapshotPlace()
        {
            if (RlvHidesLocation || _session.Client?.Avatar.Location is not { } location)
            {
                return new SnapshotPlace(string.Empty, string.Empty, 0, 0, 0);
            }

            var region = $"{RegionName} ({location.Position.X:0}, {location.Position.Y:0}, {location.Position.Z:0})";
            return new SnapshotPlace(region, string.IsNullOrWhiteSpace(ParcelName) ? region : $"{region}, {ParcelName}", location.GlobalX, location.GlobalY, location.GlobalZ);
        }

        /// <summary>The price of a texture, or null while the grid has not said it.</summary>
        public int? SnapshotTextureCost(int width, int height) =>
            _session.Client?.Uploads.Benefits is { } benefits ? BulkUploadPlanner.TextureCost(width, height, benefits) : null;

        /// <summary>Uploads a picture as a snapshot texture. Returns why it did not work, or null.</summary>
        public async Task<string?> SaveSnapshotToInventoryAsync(WorldViewportCapture capture, SnapshotPlace place, string name, int width, int height, bool cut)
        {
            if (_session.Client is not { } client || IsConnected == false)
            {
                return "Sign in to Second Life first.";
            }

            if (SnapshotTextureCost(width, height) is not { } cost)
            {
                return "The grid has not said yet what an upload costs. Try again in a moment.";
            }

            try
            {
                var data = await Task.Run(() => SnapshotSharing.ToTexture(capture, width, height, cut), SessionToken).ConfigureAwait(true);
                // PERM_ALL for the next owner, the resident's choice for group and everyone
                var permissions = GetPermissionDefaults(PermissionDefaultsCategory.Uploads).ToUploadPermissions() with { NextOwnerMask = 0x7FFFFFFF };
                var result = await client.Uploads.UploadAsync(
                    new AssetUploadRequest(AssetUploadKind.Snapshot, data)
                    {
                        Name = string.IsNullOrWhiteSpace(name) ? SnapshotSharing.TextureName(place) : name.Trim(),
                        Description = SnapshotSharing.TextureDescription(place, SelfName),
                        Permissions = permissions,
                        ExpectedUploadCost = cost,
                    },
                    SessionToken).ConfigureAwait(true);
                DiagnosticsHub.Record("snapshot", "Snapshot saved to the inventory.", new { width, height, cut, bytes = data.Length, result.ItemId, result.AssetId, result.UploadPrice });
                Announcer.Announce($"Snapshot saved to your inventory for L${result.UploadPrice:N0}.", AnnouncementPriority.Polite);
                return null;
            }
            catch (OperationCanceledException)
            {
                return "The upload was stopped because you signed out.";
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("snapshot", "Snapshot not saved to the inventory.", new { error = exception.Message });
                return ErrorText.Describe(exception);
            }
        }

        /// <summary>Sends a picture through the grid's mail. Returns why it did not work, or null.</summary>
        public async Task<string?> EmailSnapshotAsync(byte[] jpeg, SnapshotPlace place, string to, string from, string subject, string message)
        {
            if (_session.Client is not { } client || IsConnected == false)
            {
                return "Sign in to Second Life first.";
            }

            if (place.Text.Length == 0 || RlvHidesLocation)
            {
                return "The email would tell where the picture was taken, which you may not know now.";
            }

            try
            {
                var isSent = await client.Uploads.SendPostcardAsync(
                    to.Trim(), from.Trim(), subject.Trim(), message.Trim(), jpeg, place.GlobalX, place.GlobalY, place.GlobalZ, SessionToken).ConfigureAwait(true);
                // Never the address: diagnostics are copied into reports
                DiagnosticsHub.Record("snapshot", isSent ? "Snapshot sent by email." : "Snapshot not sent by email.", new { bytes = jpeg.Length });
                return isSent ? null : "The grid did not take the email. Try again, or in another region.";
            }
            catch (OperationCanceledException)
            {
                return "The email was stopped because you signed out.";
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("snapshot", "Snapshot not sent by email.", new { error = exception.GetType().Name });
                return ErrorText.Describe(exception);
            }
        }
    }
}
