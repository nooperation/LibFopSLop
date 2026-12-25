using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// The slider numbers of a shape, skin or other wearable as a file, in the form of the official "Appearance to XML"
    /// (LLVOAvatar::dumpArchetypeXML, llvoavatar.cpp:10553; dump_visual_param, :9669). Textures are not written.
    /// </summary>
    public static class WearableNumbersFile
    {
        public const long LargestFile = 4 * 1024 * 1024;

        /// <summary>The numbers a wearable type owns and a person can change, the sex of a shape among them.</summary>
        public static IEnumerable<SecondLifeVisualParamDefinition> ParametersOf(SecondLifeAvatarDefinition definition, int type)
        {
            var typeName = SecondLifeWearableTypes.Name(type);
            return definition.ParametersById.Values
                .Where(parameter => parameter.Group is 0 or 2 && string.Equals(parameter.Editor?.Wearable, typeName, StringComparison.Ordinal))
                .OrderBy(static parameter => parameter.Id);
        }

        public static string Write(SecondLifeAvatarDefinition definition, int type, string name, IReadOnlyDictionary<int, float> numbers)
        {
            var typeName = SecondLifeWearableTypes.Name(type);
            var archetype = new XElement("archetype", new XAttribute("name", Printable(name)), new XComment($" wearable: {typeName} "));
            foreach (var parameter in ParametersOf(definition, type))
            {
                var value = numbers.GetValueOrDefault(parameter.Id, parameter.DefaultWeight);
                var range = parameter.MaxWeight - parameter.MinWeight;
                var step = range > 0 ? (int)MathF.Round(Math.Clamp((value - parameter.MinWeight) / range, 0, 1) * 255) : 0;
                archetype.Add(new XElement(
                    "param",
                    new XAttribute("id", parameter.Id),
                    new XAttribute("name", parameter.Name),
                    new XAttribute("display", parameter.Editor?.Label ?? parameter.Name),
                    new XAttribute("value", value.ToString("0.000", CultureInfo.InvariantCulture)),
                    new XAttribute("u8", step),
                    new XAttribute("wearable", typeName),
                    new XAttribute("group", parameter.Group)));
            }

            return new XDocument(new XElement("linden_genepool", new XAttribute("version", "1.0"), archetype)).ToString();
        }

        /// <summary>The numbers in a file that belong to a wearable type, kept within what the sliders allow. Those of other types are left out.</summary>
        /// <exception cref="InvalidDataException">The file holds none of them, or is no such file.</exception>
        public static IReadOnlyDictionary<int, float> Read(SecondLifeAvatarDefinition definition, int type, string text)
        {
            XDocument document;
            try
            {
                using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                document = XDocument.Load(reader);
            }
            catch (XmlException exception)
            {
                throw new InvalidDataException("This is not an appearance file.", exception);
            }

            var known = ParametersOf(definition, type).ToDictionary(static parameter => parameter.Id);
            var result = new Dictionary<int, float>();
            foreach (var element in document.Descendants("param"))
            {
                if (int.TryParse(element.Attribute("id")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
                    && known.TryGetValue(id, out var parameter)
                    && float.TryParse(element.Attribute("value")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                    && float.IsFinite(value))
                {
                    result[id] = Math.Clamp(value, parameter.MinWeight, parameter.MaxWeight);
                }
            }

            return result.Count > 0 ? result : throw new InvalidDataException($"There are no numbers for {Article(SecondLifeWearableTypes.Name(type))} in this file.");
        }

        private static string Article(string name) => name is "hair" or "eyes" or "pants" or "shoes" or "socks" or "gloves" or "underpants" or "physics" ? name
            : name.Length > 0 && "aeiou".Contains(name[0]) && name != "universal" ? $"an {name}" : $"a {name}";

        private static string Printable(string name) => new([.. name.Where(static c => XmlConvert.IsXmlChar(c))]);
    }
}
