using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class AgentProfileChecks
    {
        public static async Task RunAsync(SecondLifeClient reader, SecondLifeClient subject, CancellationToken token)
        {
            var own = await reader.Avatar.GetAgentProfileAsync(reader.Avatar.Id, token);
            var peer = await reader.Avatar.GetAgentProfileAsync(subject.Avatar.Id, token);
            if (own.AgentId != reader.Avatar.Id || peer.AgentId != subject.Avatar.Id)
            {
                throw new LiveCheckException("AgentProfileIdentityMismatch");
            }


            if (peer.MemberSince.Length == 0)
            {
                throw new LiveCheckException("AgentProfileMemberSinceMissing");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "agent-profile",
                code = "AgentProfileDocumentsRead",
                own = new { online = own.Online, customerType = own.CustomerType, memberSince = own.MemberSince, groups = own.Groups.Count, picks = own.Picks.Count, hideAge = own.HideAge },
                peer = new { online = peer.Online, customerType = peer.CustomerType, memberSince = peer.MemberSince, groups = peer.Groups.Count, picks = peer.Picks.Count },
            }));

            foreach (var (label, profile) in new[] { ("own", own), ("peer", peer) })
            {
                if (profile.SlImageId == Guid.Empty)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "texture-comment",
                        code = "ProfileImageMissing",
                        who = label,
                    }));
                    continue;
                }

                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(25));
                    var texture = await reader.Inventory.GetTextureAsync(profile.SlImageId, timeout.Token);
                    var comment = TextureCommentParser.Parse(texture);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "texture-comment",
                        code = "ProfileImageRead",
                        who = label,
                        assetId = profile.SlImageId,
                        bytes = texture.Length,
                        hasComment = comment is not null,
                        uploaderId = comment?.UploaderId,
                        hasUploader = comment?.HasUploader,
                        uploadedAt = comment?.UploadedAt,
                    }));
                }
                catch (Exception exception) when (exception is not OperationCanceledException || token.IsCancellationRequested == false)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "texture-comment",
                        code = "ProfileImageFailed",
                        who = label,
                        assetId = profile.SlImageId,
                        error = exception.Message,
                    }));
                }
            }
        }
    }
}
