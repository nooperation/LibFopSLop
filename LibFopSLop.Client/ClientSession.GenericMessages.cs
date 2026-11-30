using System.Xml.Linq;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>ExperienceEvent generic dispatch: the LLSD entry plus the object and parcel names appended by the viewer.</summary>
    public sealed record ExperienceLogReceivedEvent(Guid PublicId, LlsdXml.Value Entry, string ObjectName, string ParcelName,
        IReadOnlyList<string> Parameters) : ClientEvent;

    /// <summary>URLFloater generic dispatch (llurlfloaterdispatchhandler.cpp:72).</summary>
    public sealed record UrlFloaterRequestedEvent(string Floater, string Url, LlsdXml.Value? Parameters, Guid Invoice) : ClientEvent;

    /// <summary>classifiedclickthrough generic dispatch (llpanelclassified.cpp:53-79).</summary>
    public sealed record ClassifiedClickThroughEvent(Guid ClassifiedId, int TeleportClicks, int MapClicks, int ProfileClicks) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private bool TryObserveGenericDispatch(SimGenericMessage message)
        {
            switch (message.Method)
            {
                case "ExperienceEvent":
                {
                    if (message.Parameters.Count == 0 || TryReadGenericLlsd(message.Parameters[0], out var entry) == false)
                    {
                        return true;
                    }

                    var objectName = message.Parameters.Count > 1 ? message.Parameters[1] : string.Empty;
                    var parcelName = message.Parameters.Count > 2 ? message.Parameters[2] : string.Empty;
                    _events.TryWrite(new ExperienceLogReceivedEvent(message.Invoice, entry, objectName, parcelName,
                        message.Parameters));
                    return true;
                }
                case "URLFloater":
                {
                    if (message.Parameters.Count == 0 || TryReadGenericLlsd(message.Parameters[0], out var parsed) == false
                        || parsed is not LlsdXml.Map map)
                    {
                        return true;
                    }

                    var floater = string.Empty;
                    var url = string.Empty;
                    LlsdXml.Value? parameters = null;
                    if (TextValue(map, "action") == "OpenURL" && Field(map, "action_data") is LlsdXml.Map action)
                    {
                        floater = TextValue(action, "floater_title");
                        url = TextValue(action, "floater_url");
                        parameters = Field(action, "floater_params");
                    }
                    else if (Field(map, "floater_title") is not null)
                    {
                        floater = TextValue(map, "floater_title");
                        url = TextValue(map, "floater_url");
                        parameters = Field(map, "floater_params");
                    }

                    if (url.Length > 0 && url.Contains("://", StringComparison.Ordinal) == false)
                    {
                        url = Uri.UnescapeDataString(url);
                    }

                    _events.TryWrite(new UrlFloaterRequestedEvent(floater, url, parameters, message.Invoice));
                    return true;
                }
                case "classifiedclickthrough":
                {
                    if (message.Parameters.Count != 4
                        || Guid.TryParse(message.Parameters[0], out var classifiedId) == false
                        || int.TryParse(message.Parameters[1], System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture, out var teleport) == false
                        || int.TryParse(message.Parameters[2], System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture, out var mapClicks) == false
                        || int.TryParse(message.Parameters[3], System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture, out var profile) == false)
                    {
                        return true;
                    }

                    _events.TryWrite(new ClassifiedClickThroughEvent(classifiedId, teleport, mapClicks, profile));
                    return true;
                }
                default:
                    return false;
            }
        }

        private static bool TryReadGenericLlsd(string raw, out LlsdXml.Value value)
        {
            value = new LlsdXml.Undefined();
            try
            {
                value = LlsdXml.Read(XDocument.Parse(raw));
                return true;
            }
            catch (Exception error) when (error is System.Xml.XmlException or FormatException or InvalidOperationException
                or ArgumentException)
            {
                return false;
            }
        }

        private static LlsdXml.Value? Field(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key);
        }

        private static string TextValue(LlsdXml.Map map, string key)
        {
            return Field(map, key) switch
            {
                LlsdXml.Scalar<string> text => text.Data,
                LlsdXml.Scalar<Uri> uri => uri.Data.ToString(),
                _ => string.Empty,
            };
        }
    }
}
