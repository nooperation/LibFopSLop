using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Diagnostics: sends a drag through the interface toolkit's own drag device, so the event takes the route a real one takes.
    /// The mouse of the desktop stays where it is. The device is not public, hence the reflection.
    /// </summary>
    internal static class DragProbe
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>What the window answers while the drag is over the point, and after letting go when <paramref name="drop"/>.</summary>
        public static DragDropEffects Send(TopLevel window, Point point, DataTransfer data, KeyModifiers modifiers, bool drop)
        {
            var input = typeof(DragDrop).Assembly;
            var deviceType = input.GetType("Avalonia.Input.DragDropDevice", throwOnError: true)!;
            var eventType = input.GetType("Avalonia.Input.Raw.RawDragEvent", throwOnError: true)!;
            var kindType = input.GetType("Avalonia.Input.Raw.RawDragEventType", throwOnError: true)!;
            var rootType = input.GetType("Avalonia.Input.IInputRoot", throwOnError: true)!;
            var device = deviceType.GetField("Instance", Any)!.GetValue(null)!;
            var root = FindRoot(window, rootType) ?? throw new InvalidOperationException("The window has no input root.");
            var constructor = eventType.GetConstructors(Any)[0];
            var process = deviceType.GetMethods(Any).First(method => method.Name == "ProcessRawEvent" && method.GetParameters()[0].ParameterType == eventType);
            var effects = DragDropEffects.None;
            foreach (var kind in drop ? new[] { "DragEnter", "DragOver", "Drop" } : ["DragEnter", "DragOver", "DragLeave"])
            {
                var raw = constructor.Invoke([device, Enum.Parse(kindType, kind), root, point, data, DragDropEffects.Copy | DragDropEffects.Move, (RawInputModifiers)modifiers]);
                process.Invoke(device, [raw]);
                if (kind == "DragOver")
                {
                    effects = (DragDropEffects)eventType.GetProperty("Effects")!.GetValue(raw)!;
                }
            }

            return effects;
        }

        private static object? FindRoot(TopLevel window, Type rootType)
        {
            if (rootType.IsInstanceOfType(window))
            {
                return window;
            }

            for (var type = window.GetType(); type is not null; type = type.BaseType)
            {
                foreach (var property in type.GetProperties(Any | BindingFlags.DeclaredOnly))
                {
                    if (property.GetIndexParameters().Length == 0
                        && (rootType.IsAssignableFrom(property.PropertyType) || property.Name is "PresentationSource" or "InputRoot")
                        && property.GetValue(window) is { } value
                        && rootType.IsInstanceOfType(value))
                    {
                        return value;
                    }
                }
            }

            return null;
        }
    }
}
