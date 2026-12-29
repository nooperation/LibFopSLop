using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// The saved accounts in the menu of the viewer's taskbar button (ICustomDestinationList), each a line that signs in to it
    /// (<see cref="StartArguments"/>). Windows keeps the menu, so it is there while no viewer runs.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static class TaskbarMenu
    {
        /// <summary>Windows shows about this many lines.</summary>
        internal const int MostAccounts = 10;

        /// <summary>What a viewer with the settings of a test uses, so that the menu of the user's own viewer stays as it is.</summary>
        internal const string TestApplication = "LibFopSLop.Test";

        /// <summary>The accounts a click can sign in to: those with a password kept and a name that fits on a command line.</summary>
        internal static IReadOnlyList<string> AccountsOf(IEnumerable<SavedAccount> saved) =>
            [.. saved
                .Where(static account => account.ProtectedPassword is not null && AccountShortcut.ArgumentsFor(account.Name) is not null)
                .Select(static account => account.Name.Trim())
                .Take(MostAccounts)];

        /// <summary>Puts the accounts into the menu in place of what was there; without any the menu is Windows' own again.</summary>
        /// <param name="application">Null for the program itself.</param>
        /// <exception cref="IOException">Windows did not take it.</exception>
        public static void Show(IReadOnlyList<string> accounts, string program, string? application)
        {
            var created = new List<object>();
            try
            {
                var menu = (ICustomDestinationList)Create(s_destinationList, created);
                if (accounts.Count == 0)
                {
                    menu.DeleteList(application);
                    return;
                }

                if (application is not null)
                {
                    menu.SetAppID(application);
                }

                menu.BeginList(out _, typeof(IObjectArray).GUID, out var removed);
                created.Add(removed);
                var lines = (IObjectCollection)Create(s_objectCollection, created);
                foreach (var account in accounts)
                {
                    var line = AccountShortcut.CreateLink(account, program);
                    created.Add(line);
                    SetTitle((IPropertyStore)line, $"Sign in as {account}");
                    lines.AddObject(line);
                }

                menu.AddUserTasks((IObjectArray)lines);
                menu.CommitList();
            }
            catch (Exception exception) when (exception is COMException or InvalidCastException or UnauthorizedAccessException or ArgumentException)
            {
                throw new IOException($"The menu of the taskbar button could not be changed: {exception.Message}", exception);
            }
            finally
            {
                foreach (var item in created)
                {
                    Marshal.ReleaseComObject(item);
                }
            }
        }

        private static object Create(Guid type, List<object> created)
        {
            var item = Activator.CreateInstance(Type.GetTypeFromCLSID(type, throwOnError: true)!) ?? throw new InvalidCastException();
            created.Add(item);
            return item;
        }

        private static void SetTitle(IPropertyStore store, string title)
        {
            var text = Marshal.StringToCoTaskMemUni(title);
            try
            {
                store.SetValue(s_title, new PropVariant { Type = VariantTypeText, Pointer = text });
                store.Commit();
            }
            finally
            {
                Marshal.FreeCoTaskMem(text);
            }
        }

        // VT_LPWSTR
        private const ushort VariantTypeText = 31;
        private static readonly Guid s_destinationList = new("77F10CF0-3DB5-4966-B520-B7C54FD35ED6");
        private static readonly Guid s_objectCollection = new("2D3468C1-36A7-43B6-AC24-D3F02FD9607A");

        /// <summary>PKEY_Title (propkey.h).</summary>
        private static readonly PropertyKey s_title = new() { Format = new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), Id = 2 };

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PropertyKey
        {
            public Guid Format;
            public uint Id;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropVariant
        {
            public ushort Type;
            public ushort Reserved1;
            public ushort Reserved2;
            public ushort Reserved3;
            public nint Pointer;
            public nint Second;
        }

        [ComImport]
        [Guid("6332DEBF-87B5-4670-90C0-5E57B408A49E")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICustomDestinationList
        {
            void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string application);

            void BeginList(out uint slots, in Guid type, [MarshalAs(UnmanagedType.IUnknown)] out object removed);

            void AppendCategory([MarshalAs(UnmanagedType.LPWStr)] string category, IObjectArray items);

            void AppendKnownCategory(int category);

            void AddUserTasks(IObjectArray items);

            void CommitList();

            void GetRemovedDestinations(in Guid type, [MarshalAs(UnmanagedType.IUnknown)] out object removed);

            void DeleteList([MarshalAs(UnmanagedType.LPWStr)] string? application);

            void AbortList();
        }

        [ComImport]
        [Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IObjectArray
        {
            void GetCount(out uint count);

            void GetAt(uint index, in Guid type, [MarshalAs(UnmanagedType.IUnknown)] out object item);
        }

        [ComImport]
        [Guid("5632B1A4-E38A-400A-928A-D4CD63230295")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IObjectCollection
        {
            void GetCount(out uint count);

            void GetAt(uint index, in Guid type, [MarshalAs(UnmanagedType.IUnknown)] out object item);

            void AddObject([MarshalAs(UnmanagedType.IUnknown)] object item);
        }

        [ComImport]
        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            void GetCount(out uint count);

            void GetAt(uint index, out PropertyKey key);

            void GetValue(in PropertyKey key, out PropVariant value);

            void SetValue(in PropertyKey key, in PropVariant value);

            void Commit();
        }
    }
}
