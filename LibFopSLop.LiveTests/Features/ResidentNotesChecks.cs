using System.Text;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ResidentNotesChecks
    {
        public static async Task RunAsync(SecondLifeClient writer, SecondLifeClient peer, CancellationToken token)
        {
            var target = peer.Avatar.Id;
            var baseline = await writer.Avatar.GetProfileAsync(target, token);
            var original = baseline.Notes;
            if (Encoding.UTF8.GetByteCount(original) > AvatarClient.MaximumResidentNotesBytes
                || original.Any(character => char.IsControl(character) == true && character is not ('\r' or '\n' or '\t')) == true)
            {
                throw new LiveCheckException("ResidentNotesBaselineCannotBeRestored");
            }

            var peerBaseline = await peer.Avatar.GetProfileAsync(target, token);
            var marker = $"LibFopSLop private note verification {Guid.NewGuid():N}";
            try
            {
                var changed = await writer.Avatar.SetNotesAsync(target, marker, token);
                if (changed.Notes != marker)
                {
                    throw new LiveCheckException("ResidentNotesReadbackMismatch");
                }

                var peerReadback = await peer.Avatar.GetProfileAsync(target, token);
                if (peerReadback.Notes != peerBaseline.Notes
                    || peerReadback.About != peerBaseline.About
                    || peerReadback.FirstLifeAbout != peerBaseline.FirstLifeAbout)
                {
                    throw new LiveCheckException("ResidentNotesChangedPeerProfile");
                }

                Console.WriteLine(JsonSerializer.Serialize(new { kind = "resident-notes", code = "WriterReadbackConfirmedPeerProfileUnchanged" }));
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var current = await writer.Avatar.GetProfileAsync(target, cleanup.Token);
                if (current.Notes != original)
                {
                    if (current.Notes != marker)
                    {
                        throw new LiveCheckException("ResidentNotesChangedConcurrentlyRestorationSkipped");
                    }

                    await writer.Avatar.SetNotesAsync(target, original, cleanup.Token);
                }

                var restored = await writer.Avatar.GetProfileAsync(target, cleanup.Token);
                if (restored.Notes != original)
                {
                    throw new LiveCheckException("ResidentNotesRestorationMismatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new { kind = "resident-notes", code = "OriginalPrivateNotesRestoredWithReadback" }));
            }
        }
    }
}
