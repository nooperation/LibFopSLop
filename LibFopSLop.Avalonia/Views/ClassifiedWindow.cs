using Avalonia.Controls;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>One classified ad, for a search result or a <c>secondlife:///app/classified/ID/about</c> link (LLClassifiedHandler).</summary>
    public static class ClassifiedWindow
    {
        public static async Task ShowAsync(MainViewModel owner, Window parent, Guid classifiedId, bool fromSearch)
        {
            if (owner.Client is not { } client)
            {
                return;
            }

            AvatarClassified? details = null;
            var advertiser = string.Empty;
            var viewer = new ImageViewerWindow("Classified ad", string.Empty, "Classified ad")
            {
                OpenResidentProfile = owner.RequestResidentProfile,
                BuildResidentMenu = (id, residentName) => ResidentMenu.Build(owner, parent, id, residentName),
            };
            viewer.Show(parent);
            await viewer.LoadAsync(async () =>
            {
                var read = await client.Avatar.GetClassifiedAsync(classifiedId, owner.SessionToken).ConfigureAwait(true);
                details = read;
                DiagnosticsHub.Record("classified", "Classified ad shown.", read);
                if (fromSearch == false)
                {
                    owner.CountClassifiedClick(read, "profile", fromSearch);
                }

                advertiser = (await owner.ResolveResidentNamesAsync([read.CreatorId], owner.SessionToken).ConfigureAwait(true)).GetValueOrDefault(read.CreatorId) ?? read.CreatorId.ToString("D");
                Bitmap? picture = null;
                string? error = null;
                if (read.SnapshotId != Guid.Empty)
                {
                    try
                    {
                        picture = await owner.Textures.GetTextureAsync(client, read.SnapshotId, owner.SessionToken, maximumDimension: 0).ConfigureAwait(true);
                    }
                    catch (Exception exception)
                    {
                        // The ad is worth showing without its picture
                        error = ErrorText.Describe(exception);
                    }
                }

                var text = string.Join(
                    Environment.NewLine,
                    read.Name,
                    string.Empty,
                    read.Description,
                    string.Empty,
                    $"Place: {ClassifiedPlace.Location(read)}",
                    $"By: {advertiser}",
                    ClassifiedPlace.Facts(read, client.Agent.ClassifiedCategories));
                return new ImageViewerLoadResult(picture, read.SnapshotId, Error: error, HasPicture: read.SnapshotId != Guid.Empty, Metadata: text, MetadataLinks: true);
            }).ConfigureAwait(true);

            if (details is not { } ad)
            {
                return;
            }

            viewer.Title = $"Classified ad — {ad.Name}";
            viewer.AddAction("Advertiser", () =>
            {
                owner.RequestResidentProfile(ad.CreatorId, advertiser);
                return Task.CompletedTask;
            });
            if (ad.SimName.Length > 0)
            {
                viewer.AddAction("Show on Map", () =>
                {
                    owner.ShowClassifiedOnMap(ad, fromSearch);
                    return Task.CompletedTask;
                });
                viewer.AddAction("Teleport", () => owner.TeleportToClassifiedAsync(ad, fromSearch));
            }
        }
    }
}
