using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    internal static class CapabilityExtrasChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var granted = owner.Capabilities.GetGranted();
            var results = new List<object>();

            // AbuseCategories: the viewer reads this when the report floater opens.
            try
            {
                var categories = await owner.Diagnostics.GetAbuseCategoriesAsync(cancellationToken: token);
                results.Add(new { capability = "AbuseCategories", ok = true, count = categories.Count, first = categories.FirstOrDefault()?.Category });
            }
            catch (Exception error) when (error is RegionException or GridException)
            {
                results.Add(new { capability = "AbuseCategories", ok = false, reason = error.GetType().Name });
            }

            // ProductInfoRequest: the viewer reads land sku descriptions at startup.
            try
            {
                var products = await owner.Diagnostics.GetProductInfoAsync(token);
                results.Add(new { capability = "ProductInfoRequest", ok = true, count = products.Count, firstSku = products.FirstOrDefault()?.Sku });
            }
            catch (Exception error) when (error is RegionException or GridException)
            {
                results.Add(new { capability = "ProductInfoRequest", ok = false, reason = error.GetType().Name });
            }

            // ServerReleaseNotes: the viewer reads the page (or its Location header).
            try
            {
                var notes = await owner.Diagnostics.GetServerReleaseNotesAsync(token);
                results.Add(new
                {
                    capability = "ServerReleaseNotes",
                    ok = notes.Status is >= 200 and < 400,
                    status = notes.Status,
                    length = notes.Body.Length,
                    location = notes.Location?.Host
                });
            }
            catch (Exception error) when (error is RegionException or GridException)
            {
                results.Add(new { capability = "ServerReleaseNotes", ok = false, reason = error is GridException grid ? grid.Code + ":" + grid.HttpStatus : error.GetType().Name });
            }

            // UserInfo: read the current directory visibility, then write the same value back so nothing changes.
            string? visibility = null;
            var userInfoWritten = false;
            try
            {
                var info = await owner.Avatar.GetUserInfoAsync(token);
                visibility = info.DirectoryVisibility;
                string? writeResponse = null;
                if (string.IsNullOrEmpty(visibility) == false)
                {
                    userInfoWritten = await owner.Avatar.SetDirectoryVisibilityAsync(visibility, token);
                    var body = System.Text.Encoding.UTF8.GetBytes(LibFopSLop.Protocol.LlsdXml.Write(
                        new LibFopSLop.Protocol.LlsdXml.Map(new Dictionary<string, LibFopSLop.Protocol.LlsdXml.Value>
                        {
                            ["dir_visibility"] = new LibFopSLop.Protocol.LlsdXml.Scalar<string>(visibility),
                        })));
                    var raw = await owner.Capabilities.SendAsync("UserInfo", HttpMethod.Post, token, body, LibFopSLop.Protocol.LlsdXml.MediaType);
                    writeResponse = raw.ReadText();
                }

                results.Add(new { capability = "UserInfo", ok = true, visibility, imViaEmail = info.ImViaEmail, writeAccepted = userInfoWritten, writeResponse });
            }
            catch (Exception error) when (error is RegionException or GridException)
            {
                results.Add(new { capability = "UserInfo", ok = false, reason = error.GetType().Name });
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "capability-extras",
                code = "GrantedCapabilitiesExercised",
                grantedCount = granted.Count,
                results,
            }));
        }
    }
}
