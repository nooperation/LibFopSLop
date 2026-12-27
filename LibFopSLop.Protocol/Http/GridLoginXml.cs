using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Xml;
using System.Xml.Linq;

namespace LibFopSLop.Protocol.Http
{
    internal static partial class GridLoginXml
    {
        public const string ViewerVersion = ViewerIdentity.Version;

        public static string CreateRequest(string username, LoginCredential credential, string start, LoginAnswers answers)
        {
            (var first, var last) = SplitUsername(username);
            var startLocation = NormalizeStart(start);

            var fields = new XElement("struct",
                Member("first", new XElement("string", first)),
                Member("last", new XElement("string", last)),
                Member("passwd", new XElement("string", credential.FormatForLogin())),
                Member("start", new XElement("string", startLocation)),
                Member("channel", new XElement("string", ViewerIdentity.Channel)),
                // The login service gates modern fields (including agent_appearance_service) on the viewer
                // version. This client implements the matching viewer generation's protocol surface.
                Member("version", new XElement("string", ViewerVersion)),
                Member("agree_to_tos", new XElement("boolean", answers.AgreesToTerms ? "1" : "0")),
                Member("read_critical", new XElement("boolean", answers.HasReadCriticalMessage ? "1" : "0")),
                Member("extended_errors", new XElement("boolean", "1")),
                Member("token", new XElement("string", answers.Token)),
                Member("mfa_hash", new XElement("string", answers.MultifactorHash)),
                Member("options", new XElement("array", new XElement("data", s_loginOptions.Select(option => new XElement("value", new XElement("string", option)))))));

            var request = new XElement("methodCall", new XElement("methodName", "login_to_simulator"), new XElement("params", new XElement("param", new XElement("value", fields))));
            return "<?xml version=\"1.0\"?>" + request.ToString(SaveOptions.DisableFormatting);
        }

        public static LoginData ReadResponse(XDocument document)
        {
            if (document.Root is not { } root || root.Name != "methodResponse")
            {
                throw InvalidResponse();
            }

            var envelope = RequireOnlyChild(root);
            if (envelope.Name == "fault")
            {
                var faultValue = RequireOnlyChild(envelope, "value");
                var fault = ReadStruct(faultValue);
                _ = RequireScalar(fault, "faultCode", "int", "i4");
                _ = RequireScalar(fault, "faultString", "string");
                throw new GridException(GridErrorCode.LoginFault);
            }
            if (envelope.Name != "params")
            {
                throw InvalidResponse();
            }

            var param = RequireOnlyChild(envelope, "param");
            var value = RequireOnlyChild(param, "value");
            var fields = ReadStruct(value);
            EnsureLoginSucceeded(fields);

            var agent = ReadGuid(fields, "agent_id");
            var session = ReadGuid(fields, "session_id");
            var circuitCode = ReadUInt32(fields, "circuit_code", allowSigned: true);
            var port = ReadUInt32(fields, "sim_port");
            var addressText = RequireScalar(fields, "sim_ip", "string");
            if (circuitCode == 0
                || port is 0 or > 65535
                || !IPAddress.TryParse(addressText, out var address)
                || address.AddressFamily != AddressFamily.InterNetwork
                || address.ToString() != addressText
                || address.Equals(IPAddress.Any)
                || address.Equals(IPAddress.Broadcast))
            {
                throw InvalidResponse();
            }

            var regionX = ReadUInt32(fields, "region_x");
            var regionY = ReadUInt32(fields, "region_y");
            var regionHandle = ((ulong)regionX << 32) | regionY;

            var seedText = RequireScalar(fields, "seed_capability", "string");
            if (!Uri.TryCreate(seedText, UriKind.Absolute, out var seed) || !GridHttp.IsHttpsCapability(seed))
            {
                throw new GridException(GridErrorCode.InvalidSeedEndpoint);
            }

            Uri? appearanceService = null;
            var appearanceStatus = "absent";
            string? appearanceHost = null;
            if (fields.ContainsKey("agent_appearance_service") == true)
            {
                var appearanceText = RequireScalar(fields, "agent_appearance_service", "string");
                if (appearanceText.Length == 0)
                {
                    appearanceStatus = "empty";
                }
                else if (Uri.TryCreate(appearanceText, UriKind.Absolute, out var parsedAppearance) == false)
                {
                    appearanceStatus = "invalid";
                }
                else
                {
                    appearanceHost = parsedAppearance.Host;
                    if (GridHttp.IsAssetUri(parsedAppearance) == true)
                    {
                        appearanceService = parsedAppearance;
                        appearanceStatus = parsedAppearance.Scheme == Uri.UriSchemeHttps ? "valid" : "valid-http";
                    }
                    else
                    {
                        appearanceStatus = "invalid-scheme:" + parsedAppearance.Scheme;
                    }
                }
            }

            return new LoginData(agent, session, circuitCode, new IPEndPoint(address, (int)port), regionHandle, seed)
            {
                SecureSession = fields.ContainsKey("secure_session_id") ? ReadGuid(fields, "secure_session_id") : Guid.Empty,
                MultifactorHash = fields.ContainsKey("mfa_hash") ? RequireScalar(fields, "mfa_hash", "string") : string.Empty,
                ClockOffset = ReadClockOffset(fields),
                AppearanceService = appearanceService,
                AppearanceServiceStatus = appearanceStatus,
                AppearanceServiceHost = appearanceHost,
                ResponseFields = fields.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
                Inventory = ReadInventory(fields, "inventory-root", "inventory-skeleton"),
                Library = ReadInventory(fields, "inventory-lib-root", "inventory-skel-lib"),
                LibraryOwnerId = ReadLibraryOwner(fields),
                Benefits = ReadBenefits(fields),
                Gestures = ReadGestures(fields),
                EventCategories = ReadEventCategories(fields),
                EventNotifications = ReadEventNotifications(fields),
                ClassifiedCategories = ReadClassifiedCategories(fields),
                Buddies = ReadBuddyList(fields),
                AgentAccessMax = fields.ContainsKey("agent_access_max") ? RequireScalar(fields, "agent_access_max", "string") : string.Empty,
                AgentRegionAccess = fields.ContainsKey("agent_region_access") ? RequireScalar(fields, "agent_region_access", "string") : string.Empty,
            };
        }

        private static TimeSpan? ReadClockOffset(Dictionary<string, XElement> fields)
        {
            return fields.TryGetValue("seconds_since_epoch", out var field)
                && uint.TryParse(field.Value.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
                && seconds != 0
                    ? DateTimeOffset.FromUnixTimeSeconds(seconds) - TrueTime.ComputerUtcNow
                    : null;
        }

        private const int MaximumLoginMessage = 20_000;

        private static void EnsureLoginSucceeded(Dictionary<string, XElement> fields)
        {
            var status = RequireScalar(fields, "login", "string", "boolean");
            if (fields["login"].Elements().FirstOrDefault()?.Name == "boolean")
            {
                status = status switch
                {
                    "1" => "true",
                    "0" => "false",
                    _ => throw InvalidResponse(),
                };
            }

            var reason = fields.ContainsKey("reason") ? RequireScalar(fields, "reason", "string") : string.Empty;
            var message = fields.ContainsKey("message") ? RequireScalar(fields, "message", "string").Trim() : string.Empty;
            message = message.Length > MaximumLoginMessage ? message[..MaximumLoginMessage] : message;
            var hash = fields.ContainsKey("mfa_hash") ? RequireScalar(fields, "mfa_hash", "string") : null;
            GridErrorCode? challenge = reason switch
            {
                "mfa_challenge" => GridErrorCode.MfaRequired,
                "tos" => GridErrorCode.TermsRequired,
                "critical" => GridErrorCode.CriticalMessageRequired,
                "update" => GridErrorCode.UpdateRequired,
                _ => null,
            };

            if (challenge is GridErrorCode code)
            {
                throw new GridException(code) { LoginReason = reason, ServerMessage = message, MultifactorHash = hash };
            }
            if (status == "indeterminate" || HasContinuationField(fields, "next_url") || HasContinuationField(fields, "next_method"))
            {
                throw new GridException(GridErrorCode.LoginContinuationNotSupported);
            }
            if (status == "false")
            {
                throw new GridException(GridErrorCode.LoginRejected) { LoginReason = reason, ServerMessage = message, MultifactorHash = hash };
            }
            if (status != "true")
            {
                throw InvalidResponse();
            }
        }

        private static bool HasContinuationField(Dictionary<string, XElement> fields, string name)
        {
            return fields.ContainsKey(name) && RequireScalar(fields, name, "string").Length > 0;
        }

        private static (string First, string Last) SplitUsername(string username)
        {
            if (string.IsNullOrWhiteSpace(username))
            {
                throw new GridException(GridErrorCode.InvalidCredentials);
            }

            var name = username.Trim();
            var separator = name.IndexOfAny([' ', '.', '_']);
            var first = separator < 0 ? name : name[..separator];
            var last = separator < 0 ? "Resident" : name[(separator + 1)..].Trim();
            if (!IsNamePart(first) || !IsNamePart(last))
            {
                throw new GridException(GridErrorCode.InvalidCredentials);
            }

            VerifyXmlText(name, GridErrorCode.InvalidCredentials);
            return (first, last);
        }

        private static bool IsNamePart(string part)
        {
            return part.Length > 0 && !part.Any(character =>
                char.IsWhiteSpace(character) || char.IsControl(character) || character is '.' or '_' or '@');
        }

        private static string NormalizeStart(string start)
        {
            if (string.IsNullOrWhiteSpace(start))
            {
                return "last";
            }

            var location = start.Trim();
            if (location.Equals("last", StringComparison.OrdinalIgnoreCase))
            {
                return "last";
            }
            if (location.Equals("home", StringComparison.OrdinalIgnoreCase))
            {
                return "home";
            }

            var parts = location.Split('/', StringSplitOptions.TrimEntries);
            var region = Uri.UnescapeDataString(parts[0]);
            if (parts.Length is not (1 or 3 or 4) || region.Length == 0 || region.IndexOfAny(['/', ':', '\\', '&', '?', '#']) >= 0 || region.Any(char.IsControl) == true)
            {
                throw new GridException(GridErrorCode.InvalidStart);
            }

            VerifyXmlText(region, GridErrorCode.InvalidStart);
            var x = parts.Length >= 3 ? ParseCoordinate(parts[1], 256) : 128;
            var y = parts.Length >= 3 ? ParseCoordinate(parts[2], 256) : 128;
            var z = parts.Length == 4 ? ParseCoordinate(parts[3], 4096) : 0;

            // Keep raw separators here; the XML serializer escapes them once on the wire.
            return FormattableString.Invariant($"uri:{region}&{x}&{y}&{z}");
        }

        private static decimal ParseCoordinate(string text, decimal max)
        {
            if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) || number < 0 || number > max)
            {
                throw new GridException(GridErrorCode.InvalidStart);
            }

            return number;
        }

        private static void VerifyXmlText(string text, GridErrorCode errorCode)
        {
            try
            {
                XmlConvert.VerifyXmlChars(text);
            }
            catch (XmlException)
            {
                throw new GridException(errorCode);
            }
        }

        private static XElement Member(string name, XElement typedValue)
        {
            return new XElement("member", new XElement("name", name), new XElement("value", typedValue));
        }

        private static bool HasOnlyChildElements(XElement element)
        {
            return !element.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value));
        }

        private static XElement RequireOnlyChild(XElement parent, XName? name = null)
        {
            using var elements = parent.Elements().GetEnumerator();
            if (!HasOnlyChildElements(parent) || !elements.MoveNext())
            {
                throw InvalidResponse();
            }

            var child = elements.Current;
            if ((name != null && child.Name != name) || elements.MoveNext())
            {
                throw InvalidResponse();
            }

            return child;
        }

        private static Dictionary<string, XElement> ReadStruct(XElement value)
        {
            var structure = RequireOnlyChild(value, "struct");
            if (!HasOnlyChildElements(structure))
            {
                throw InvalidResponse();
            }

            var fields = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var member in structure.Elements())
            {
                if (member.Name != "member" || !HasOnlyChildElements(member))
                {
                    throw InvalidResponse();
                }

                var children = member.Elements().Take(3).ToArray();
                if (children.Length != 2 || children[0].Name != "name" || children[0].HasElements || children[1].Name != "value" || !fields.TryAdd(children[0].Value, children[1]))
                {
                    throw InvalidResponse();
                }
            }

            return fields;
        }

        private static string RequireScalar(Dictionary<string, XElement> fields, string name, params XName[] types)
        {
            if (!fields.TryGetValue(name, out var value))
            {
                throw InvalidResponse();
            }
            if (!value.HasElements && types.Contains((XName)"string"))
            {
                return value.Value;
            }

            var typedValue = RequireOnlyChild(value);
            if (!types.Contains(typedValue.Name) || typedValue.HasElements)
            {
                throw InvalidResponse();
            }

            return typedValue.Value;
        }

        private static Guid ReadGuid(Dictionary<string, XElement> fields, string name)
        {
            if (!Guid.TryParseExact(RequireScalar(fields, name, "string"), "D", out var result) || result == Guid.Empty)
            {
                throw InvalidResponse();
            }

            return result;
        }

        private static uint ReadUInt32(Dictionary<string, XElement> fields, string name, bool allowSigned = false)
        {
            var text = RequireScalar(fields, name, "string", "int", "i4");
            if (uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var result))
            {
                return result;
            }

            // Some XML-RPC encoders represent the unsigned circuit bits as a signed 32-bit integer.
            if (allowSigned && int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var signed) && signed < 0)
            {
                return unchecked((uint)signed);
            }

            throw InvalidResponse();
        }

        private static GridException InvalidResponse()
        {
            return new GridException(GridErrorCode.InvalidLoginResponse);
        }
    }
}
