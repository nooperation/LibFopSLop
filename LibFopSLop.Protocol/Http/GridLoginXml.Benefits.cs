using System.Globalization;
using System.Xml.Linq;

namespace LibFopSLop.Protocol.Http
{
    internal static partial class GridLoginXml
    {
        // Account benefits arrive in the login reply, not through the unused ViewerBenefits capability.
        private static ViewerBenefits? ReadBenefits(Dictionary<string, XElement> fields)
        {
            if (fields.TryGetValue("account_level_benefits", out var value) == false)
            {
                return null;
            }

            var document = RequireOnlyChild(value);
            if (document.Name == "string")
            {
                if (string.IsNullOrWhiteSpace(document.Value) == true)
                {
                    return null;
                }

                try
                {
                    return ViewerBenefits.Read(LlsdXml.Read(XDocument.Parse(document.Value)));
                }
                catch (Exception error) when (error is System.Xml.XmlException or LlsdXml.ParseException or GridException)
                {
                    return null;
                }
            }

            if (document.Name != "struct")
            {
                return null;
            }

            var entries = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal);
            foreach (var member in document.Elements())
            {
                if (member.Name != "member" || HasOnlyChildElements(member) == false)
                {
                    return null;
                }

                var children = member.Elements().Take(3).ToArray();
                if (children.Length != 2 || children[0].Name != "name" || children[1].Name != "value" || children[0].HasElements == true)
                {
                    return null;
                }

                if (ReadBenefitValue(children[1]) is { } benefit)
                {
                    entries[children[0].Value] = benefit;
                }
            }

            return ViewerBenefits.Read(new LlsdXml.Map(entries));
        }

        private static LlsdXml.Value? ReadBenefitValue(XElement value)
        {
            var child = RequireOnlyChild(value);
            switch (child.Name.ToString())
            {
                case "integer" or "int" or "i4" when int.TryParse(child.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number):
                    return new LlsdXml.Scalar<int>(number);
                case "boolean" when child.Value is "1" or "true":
                    return new LlsdXml.Scalar<bool>(true);
                case "boolean" when child.Value is "0" or "false":
                    return new LlsdXml.Scalar<bool>(false);
                case "string":
                    return new LlsdXml.Scalar<string>(child.Value);
                case "array":
                    return ReadBenefitArray(child);
                default:
                    return null;
            }
        }

        private static LlsdXml.Value ReadBenefitArray(XElement array)
        {
            var items = new List<LlsdXml.Value>();
            var data = RequireOnlyChild(array, "data");
            if (HasOnlyChildElements(data) == false || data.Elements().Any(element => element.Name != "value") == true)
            {
                return new LlsdXml.Array(Array.Empty<LlsdXml.Value>());
            }

            foreach (var item in data.Elements())
            {
                if (ReadBenefitValue(item) is { } converted)
                {
                    items.Add(converted);
                }
            }

            return new LlsdXml.Array(items.AsReadOnly());
        }
    }
}
