using System.Reflection;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    /// <summary>
    /// The two largest classes may hold structs of their own library and of the core library only. With one of any other library
    /// inside, code compiled ahead has to look up where each field lies, which the runtime refuses for fields beyond 4 KB: the
    /// phone then compiles hundreds of methods at each start (docs/android-todo.md, PH35). A StrongBox around the struct helps.
    /// </summary>
    public sealed class LargeClassLayoutTests
    {
        private const BindingFlags OwnFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        [Fact]
        public void TheMainViewModelHoldsNoStructsOfOtherLibraries() => Assert.Empty(ForeignStructs(typeof(MainViewModel)));

        [Fact]
        public void TheClientSessionHoldsNoStructsOfOtherLibraries()
        {
            var session = typeof(SecondLifeClient).Assembly.GetType("LibFopSLop.Client.ClientSession", throwOnError: true)!;
            Assert.Empty(ForeignStructs(session));
        }

        private static List<string> ForeignStructs(Type owner) =>
        [
            .. owner.GetFields(OwnFields)
                .Where(field => LibrariesIn(field.FieldType).Any(library => library != owner.Assembly && library != typeof(object).Assembly))
                .Select(static field => $"{field.Name}: {field.FieldType}"),
        ];

        private static IEnumerable<Assembly> LibrariesIn(Type type)
        {
            if (type.IsValueType == false || type.IsPrimitive || type.IsEnum)
            {
                return [];
            }

            return type.GetFields(OwnFields).SelectMany(static field => LibrariesIn(field.FieldType)).Append(type.Assembly);
        }
    }
}
