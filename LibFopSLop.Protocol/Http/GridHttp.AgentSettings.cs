    /// <summary>The HomeLocation response: success plus the simulator-justified position, when echoed.</summary>
    public sealed record HomeLocationReply(bool Success, System.Numerics.Vector3? Position);

namespace LibFopSLop.Protocol.Http
{
    /// <summary>The account's maximum maturity preference, as the viewer names it on the wire.</summary>
    public enum MaturityPreference
    {
        Pg,
        Mature,
        Adult,
    }

    public sealed partial class GridHttp
    {
        /// <summary>Posts the viewer language setting (llagentlanguage.cpp:54-71).</summary>
        public async Task SetAgentLanguageAsync(RegionCapabilities grants, string language, bool languageIsPublic, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(language);
            var body = Body(new Dictionary<string, LlsdXml.Value>
            {
                ["language"] = new LlsdXml.Scalar<string>(language.Trim()),
                ["language_is_public"] = new LlsdXml.Scalar<bool>(languageIsPublic),
            });
            await SendCapabilityAsync(grants, "UpdateAgentLanguage", HttpMethod.Post, token, body, LlsdXml.MediaType).ConfigureAwait(false);
        }

        /// <summary>
        /// Posts the maximum maturity preference through UpdateAgentInformation (llagent.cpp:2946-3011) and returns the
        /// value the server echoes back in <c>access_prefs.max</c>, which is the only readback the capability offers.
        /// </summary>
        public async Task<MaturityPreference> SetMaturityPreferenceAsync(RegionCapabilities grants, MaturityPreference preference, CancellationToken token)
        {
            var body = Body(new Dictionary<string, LlsdXml.Value>
            {
                ["access_prefs"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["max"] = new LlsdXml.Scalar<string>(MaturityName(preference)),
                }),
            });
            var response = await SendCapabilityAsync(grants, "UpdateAgentInformation", HttpMethod.Post, token, body, LlsdXml.MediaType).ConfigureAwait(false);
            if (response.ReadLlsdXml() is not LlsdXml.Map map
                || Field(map, "access_prefs") is not LlsdXml.Map prefs
                || Field(prefs, "max") is not LlsdXml.Scalar<string> max)
            {
                throw InvalidCapability(response.Status);
            }

            return MaturityName(max.Data.Trim());
        }

        /// <summary>
        /// Sets the home location to a region position with the HomeLocation capability (llagent.cpp:2576-2627). The viewer
        /// posts <c>LocationId</c> 1 (home), the region-local position and the look-at axis, and treats a string
        /// <c>success</c> of "true" as acceptance; the server also echoes a chat alert.
        /// </summary>
        public async Task<bool> SetHomeLocationAsync(RegionCapabilities grants, System.Numerics.Vector3 position, System.Numerics.Vector3 lookAt,
            CancellationToken token)
        {
            var reply = await SetHomeLocationDetailedAsync(grants, position, lookAt, token).ConfigureAwait(false);
            return reply.Success && reply.Position is not null;
        }

        /// <summary>
        /// The viewer requires both success and the echoed HomeLocation.LocationPos before applying the new home.
        /// </summary>
        public async Task<HomeLocationReply> SetHomeLocationDetailedAsync(RegionCapabilities grants, System.Numerics.Vector3 position,
            System.Numerics.Vector3 lookAt, CancellationToken token)
        {
            var body = Body(new Dictionary<string, LlsdXml.Value>
            {
                ["HomeLocation"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["LocationId"] = new LlsdXml.Scalar<int>(1),
                    ["LocationPos"] = Vector(position),
                    ["LocationLookAt"] = Vector(lookAt),
                }),
            });
            var response = await SendCapabilityAsync(grants, "HomeLocation", HttpMethod.Post, token, body, LlsdXml.MediaType).ConfigureAwait(false);
            if (response.ReadLlsdXml() is not LlsdXml.Map map)
            {
                throw InvalidCapability(response.Status);
            }

            var success = Field(map, "success") switch
            {
                LlsdXml.Scalar<bool> flag => flag.Data,
                LlsdXml.Scalar<string> text => string.Equals(text.Data, "true", StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
            System.Numerics.Vector3? echoed = null;
            if (map.Entries.GetValueOrDefault("HomeLocation") is LlsdXml.Map home
                && home.Entries.GetValueOrDefault("LocationPos") is LlsdXml.Map echoedPosition)
            {
                var x = ReadNumber(echoedPosition, "X");
                var y = ReadNumber(echoedPosition, "Y");
                var z = ReadNumber(echoedPosition, "Z");
                if (x is not null && y is not null && z is not null)
                {
                    echoed = new System.Numerics.Vector3(x.Value, y.Value, z.Value);
                }
            }

            return new HomeLocationReply(success, echoed);
        }

        private static float? ReadNumber(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<double> real => (float)real.Data,
                LlsdXml.Scalar<int> integer => integer.Data,
                LlsdXml.Scalar<uint> unsigned => unsigned.Data,
                _ => null,
            };
        }

        private static LlsdXml.Map Vector(System.Numerics.Vector3 value)
        {
            return new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["X"] = new LlsdXml.Scalar<double>(value.X),
                ["Y"] = new LlsdXml.Scalar<double>(value.Y),
                ["Z"] = new LlsdXml.Scalar<double>(value.Z),
            });
        }
        private static string MaturityName(MaturityPreference preference) => preference switch
        {
            MaturityPreference.Pg => "PG",
            MaturityPreference.Mature => "M",
            MaturityPreference.Adult => "A",
            _ => "U",
        };

        private static MaturityPreference MaturityName(string value) => value switch
        {
            "PG" => MaturityPreference.Pg,
            "M" => MaturityPreference.Mature,
            "A" => MaturityPreference.Adult,
            _ => throw new GridException(GridErrorCode.InvalidCapabilityResponse),
        };

        private static byte[] Body(Dictionary<string, LlsdXml.Value> fields)
        {
            return System.Text.Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(fields)));
        }
    }
}