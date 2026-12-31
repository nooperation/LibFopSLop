using Android.Content;
using Android.Provider;
using AndroidX.Core.Content;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol;

namespace LibFopSLop.Phone;

/// <summary>Hands pictures to the phone: into its gallery, or to another app. Neither needs a permission.</summary>
[ContentProvider([Authority], Name = "org.libfopslop.viewer.SharedFiles", Exported = false, GrantUriPermissions = true)]
[MetaData("android.support.FILE_PROVIDER_PATHS", Resource = "@xml/shared_files")]
internal sealed class SharedFiles : FileProvider
{
    private const string Authority = "org.libfopslop.viewer.shared";
    private const string JpegType = "image/jpeg";
    private const string Album = "Pictures/FopSLop Viewer";

    /// <summary>Puts the picture where the phone keeps its pictures. Throws when there is no room.</summary>
    public static void SaveToGallery(byte[] jpeg)
    {
        var resolver = global::Android.App.Application.Context.ContentResolver ?? throw new IOException("The phone's pictures cannot be reached.");
        var values = new ContentValues();
        values.Put(MediaStore.IMediaColumns.DisplayName, NameNow());
        values.Put(MediaStore.IMediaColumns.MimeType, JpegType);
        values.Put(MediaStore.IMediaColumns.RelativePath, Album);
        // Nobody sees it before it is whole
        values.Put(MediaStore.IMediaColumns.IsPending, 1);
        var place = resolver.Insert(MediaStore.Images.Media.GetContentUri(MediaStore.VolumeExternalPrimary)!, values) ?? throw new IOException("The phone did not take the picture.");
        try
        {
            using (var stream = resolver.OpenOutputStream(place) ?? throw new IOException("The phone did not take the picture."))
            {
                stream.Write(jpeg);
            }

            var done = new ContentValues();
            done.Put(MediaStore.IMediaColumns.IsPending, 0);
            resolver.Update(place, done, null, null);
        }
        catch
        {
            resolver.Delete(place, null, null);
            throw;
        }
    }

    /// <summary>The file other apps are given to read.</summary>
    public static Java.IO.File KeepForSharing(byte[] jpeg)
    {
        var folder = Path.Combine(global::Android.App.Application.Context.CacheDir!.AbsolutePath, "shared");
        // The app that got the last one has read it by now
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }

        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, NameNow());
        File.WriteAllBytes(path, jpeg);
        return new Java.IO.File(path);
    }

    /// <summary>Android's own list of apps and people to send it to.</summary>
    public static void Share(global::Android.App.Activity activity, Java.IO.File file)
    {
        var address = GetUriForFile(activity, Authority, file);
        var send = new Intent(Intent.ActionSend);
        send.SetType(JpegType);
        send.PutExtra(Intent.ExtraStream, address);
        send.AddFlags(ActivityFlags.GrantReadUriPermission);
        // For the small picture over the list
        send.ClipData = ClipData.NewRawUri(string.Empty, address);
        activity.StartActivity(Intent.CreateChooser(send, (string?)null));
    }

    private static string NameNow() => SnapshotFiles.Name(TrueTime.Now.LocalDateTime) + ".jpg";
}
