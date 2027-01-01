using Avalonia;
using Avalonia.Layout;
using Avalonia.Media;

namespace LibFopSLop.Phone;

/// <summary>The pictures on the buttons: lines on a square of 24, drawn for this app.</summary>
internal static class PhoneIcons
{
    public static readonly Geometry Menu = Of("M4,7 H20 M4,12 H20 M4,17 H20");
    public static readonly Geometry Chat = Of("M4,5 H20 V16 H11 L6,20 V16 H4 Z");
    public static readonly Geometry Map = Of("M3,6 L9,4 L15,6 L21,4 V18 L15,20 L9,18 L3,20 Z M9,4 V18 M15,6 V20");
    public static readonly Geometry Place = Of("M12,21 C12,21 5,14.5 5,9.5 A7,7 0 0 1 19,9.5 C19,14.5 12,21 12,21 Z " + Circle(12, 9.5, 2.5));
    public static readonly Geometry Person = Of(Circle(12, 8, 4) + "M4,20.5 C4,16.5 7.5,14.5 12,14.5 C16.5,14.5 20,16.5 20,20.5");
    public static readonly Geometry People = Of(Circle(9, 8, 3.5) + "M2.5,20 C2.5,16.2 5.4,14.4 9,14.4 C12.6,14.4 15.5,16.2 15.5,20 M16,4.6 A3.5,3.5 0 0 1 16,11.4 M18,14.8 C20.2,15.5 21.5,17.2 21.5,20");
    public static readonly Geometry AddPerson = Of(Circle(9, 8, 3.5) + "M2.5,20 C2.5,16.2 5.4,14.4 9,14.4 C12.6,14.4 15.5,16.2 15.5,20 M19,8 V14 M16,11 H22");
    public static readonly Geometry RemovePerson = Of(Circle(9, 8, 3.5) + "M2.5,20 C2.5,16.2 5.4,14.4 9,14.4 C12.6,14.4 15.5,16.2 15.5,20 M16,11 H22");
    public static readonly Geometry Settings = Of("M4,7 H13 M18,7 H20 M4,17 H6 M11,17 H20 " + Circle(15.5, 7, 2.5) + Circle(8.5, 17, 2.5));
    public static readonly Geometry World = Of("M12,3 L20,7.5 V16.5 L12,21 L4,16.5 V7.5 Z M4,7.5 L12,12 L20,7.5 M12,12 V21");
    public static readonly Geometry Quiet = Of("M19.5,14.5 A8,8 0 1 1 9.5,4.5 A6.5,6.5 0 0 0 19.5,14.5 Z");
    public static readonly Geometry Up = Of("M12,20 V5 M6,11 L12,5 L18,11");
    public static readonly Geometry Down = Of("M12,4 V19 M6,13 L12,19 L18,13");
    public static readonly Geometry Fly = Of("M6,12 L12,6 L18,12 M6,19 L12,13 L18,19");
    public static readonly Geometry Land = Of("M6,5 L12,11 L18,5 M6,12 L12,18 L18,12 M5,21 H19");
    public static readonly Geometry Run = Of("M13,3 L5,14 H11 L10,21 L19,10 H13 Z");
    public static readonly Geometry Walk = Of("M5,12 H19 M13,6 L19,12 L13,18");
    public static readonly Geometry Sit = Of("M7,4 V20 M7,13 H17 V20");
    public static readonly Geometry Stand = Of(Circle(12, 4.5, 2) + "M12,9 V15 M8,10.5 H16 M12,15 L9,21 M12,15 L15,21");
    public static readonly Geometry Camera = Of("M4,8 H8 L10,5 H14 L16,8 H20 V19 H4 Z " + Circle(12, 13, 3.2));
    public static readonly Geometry SignOut = Of("M14,4 H5 V20 H14 M10,12 H21 M17,8 L21,12 L17,16");
    public static readonly Geometry Back = Of("M20,12 H5 M11,6 L5,12 L11,18");
    public static readonly Geometry Close = Of("M6,6 L18,18 M18,6 L6,18");
    public static readonly Geometry Send = Of("M4,4 L21,12 L4,20 L7,12 Z M7,12 H20");
    public static readonly Geometry Plus = Of("M12,5 V19 M5,12 H19");
    public static readonly Geometry Minus = Of("M5,12 H19");
    public static readonly Geometry Here = Of(Circle(12, 12, 6) + Circle(12, 12, 1.5) + "M12,2 V6 M12,18 V22 M2,12 H6 M18,12 H22");
    public static readonly Geometry Home = Of("M4,11 L12,4 L20,11 M6,9.5 V20 H18 V9.5");
    public static readonly Geometry Star = Of("M12,3.5 L14.6,9.2 L20.8,9.9 L16.2,14.1 L17.5,20.2 L12,17.1 L6.5,20.2 L7.8,14.1 L3.2,9.9 L9.4,9.2 Z");
    public static readonly Geometry Clock = Of(Circle(12, 12, 8.5) + "M12,7 V12 L15.5,14");
    public static readonly Geometry Next = Of("M9,6 L15,12 L9,18");
    public static readonly Geometry Previous = Of("M15,6 L9,12 L15,18");
    public static readonly Geometry Block = Of(Circle(12, 12, 8.5) + "M6,6 L18,18");
    public static readonly Geometry Touch = Of(Circle(12, 12, 3) + Circle(12, 12, 8.5));
    public static readonly Geometry Chosen = Of(Circle(12, 12, 8.5) + Circle(12, 12, 3) + Circle(12, 12, 1.2));
    public static readonly Geometry Check = Of("M5,12.5 L10,17.5 L19,7");
    public static readonly Geometry NotChosen = Of(Circle(12, 12, 8.5));
    public static readonly Geometry Eye = Of("M2,12 C6,5.5 18,5.5 22,12 C18,18.5 6,18.5 2,12 Z " + Circle(12, 12, 3));
    public static readonly Geometry Bell = Of("M5,17 H19 C17.5,15.5 17,14 17,10.5 A5,5 0 0 0 7,10.5 C7,14 6.5,15.5 5,17 Z M10,20 H14");
    public static readonly Geometry About = Of(Circle(12, 12, 9) + "M12,11 V17 M12,7 V7.6");
    public static readonly Geometry Search = Of(Circle(10.5, 10.5, 6.5) + "M15.5,15.5 L21,21");
    public static readonly Geometry More = Of(Circle(12, 5, 0.6) + Circle(12, 12, 0.6) + Circle(12, 19, 0.6));
    public static readonly Geometry Copy = Of("M9,9 H20 V20 H9 Z M15,9 V4 H4 V15 H9");
    public static readonly Geometry Note = Of("M6,3 H14 L19,8 V21 H6 Z M14,3 V8 H19 M9,12.5 H16 M9,16.5 H16");
    public static readonly Geometry Edit = Of("M4,20 L5,15.5 L16,4.5 L19.5,8 L8.5,19 Z M13.5,7 L17,10.5");
    public static readonly Geometry Notice = Of("M4,10 V14 H7 L16,19 V5 L7,10 Z M8,14 L9.5,20 H12 M19,9.5 V14.5");
    public static readonly Geometry Hanger = Of("M9.5,7 A2.5,2.5 0 1 1 12,9.5 V11 L21,17 C22,18 21.5,19 20.5,19 H3.5 C2.5,19 2,18 3,17 L12,11");
    public static readonly Geometry Undo = Of("M8,5 L4,9 L8,13 M4,9 H14.5 A5,5 0 0 1 14.5,19 H8");
    public static readonly Geometry Gift = Of("M4,11 H20 V21 H4 Z M3,7 H21 V11 H3 Z M12,7 V21 M12,7 C10,2 6,3 7.5,6 C8,7 12,7 12,7 C12,7 16,7 16.5,6 C18,3 14,2 12,7");
    public static readonly Geometry Cart = Of("M2.5,4 H5.5 L8,15 H18 L20.5,7.5 H6.3 " + Circle(9.5, 19, 1.3) + Circle(16.5, 19, 1.3));
    public static readonly Geometry Money = Of(Circle(12, 12, 8.5) + "M10,7.5 V16 H15");
    public static readonly Geometry Trash = Of("M4,7 H20 M9,7 V4 H15 V7 M6.5,7 L7.5,20.5 H16.5 L17.5,7 M10,11 V16.5 M14,11 V16.5");
    public static readonly Geometry Folder = Of("M3,6 H10 L12,8.5 H21 V19 H3 Z");
    public static readonly Geometry Picture = Of("M3,5 H21 V19 H3 Z M3,16 L9,11 L14,15.5 L17,13 L21,16.5 " + Circle(16, 9, 1.4));
    public static readonly Geometry Music = Of("M9,17.5 V5 L19,3 V15.5 " + Circle(6.5, 17.5, 2.5) + Circle(16.5, 15.5, 2.5));
    public static readonly Geometry Play = Of("M7,4.5 L19,12 L7,19.5 Z");
    public static readonly Geometry Stop = Of("M6,6 H18 V18 H6 Z");
    public static readonly Geometry Open = Of("M14,4 H20 V10 M20,4 L11,13 M18,14 V20 H4 V6 H10");

    public static readonly Geometry Microphone = Of(MicrophoneLines);
    public static readonly Geometry MicrophoneOff = Of(MicrophoneLines + " M4,3 L20,21");
    public static readonly Geometry Headset = Of("M4,14 V12 A8,8 0 0 1 20,12 V14 M4,13.5 H7 V19.5 H5.5 A1.5,1.5 0 0 1 4,18 Z M20,13.5 H17 V19.5 H18.5 A1.5,1.5 0 0 0 20,18 Z");
    public static readonly Geometry Loud = Of("M4,9.5 V14.5 H7.5 L12.5,19 V5 L7.5,9.5 Z M15.5,9 A4.5,4.5 0 0 1 15.5,15 M18,6.5 A8,8 0 0 1 18,17.5");
    public static readonly Geometry Phone = Of("M6.5,3.5 H9.5 L11,8 L8.8,9.8 C9.9,12 12,14.1 14.2,15.2 L16,13 L20.5,14.5 V17.5 C20.5,19.2 19.2,20.5 17.5,20.5 C10,20.5 3.5,14 3.5,6.5 C3.5,4.8 4.8,3.5 6.5,3.5 Z");
    public static readonly Geometry HangUp = Of("M3,14 C3,9 21,9 21,14 V16 C21,16.6 20.6,17 20,17 L16.5,16.2 C16,16 15.7,15.6 15.7,15 V13 C13.5,12.2 10.5,12.2 8.3,13 V15 C8.3,15.6 8,16 7.5,16.2 L4,17 C3.4,17 3,16.6 3,16 Z");

    private const string MicrophoneLines = "M12,3 A3,3 0 0 1 15,6 V11 A3,3 0 0 1 9,11 V6 A3,3 0 0 1 12,3 Z M5.5,11 A6.5,6.5 0 0 0 18.5,11 M12,17.5 V21 M8.5,21 H15.5";

    public static global::Avalonia.Controls.Shapes.Path Draw(Geometry icon, double size = 24, IBrush? brush = null) => new()
    {
        Data = icon,
        Width = size,
        Height = size,
        Stretch = Stretch.None,
        RenderTransform = size == 24 ? null : new ScaleTransform(size / 24, size / 24),
        // The lines are not laid out smaller, so they shrink towards the corner they start from
        RenderTransformOrigin = RelativePoint.TopLeft,
        Stroke = brush ?? PhoneStyle.Ink,
        StrokeThickness = 2,
        StrokeLineCap = PenLineCap.Round,
        StrokeJoin = PenLineJoin.Round,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false,
    };

    private static Geometry Of(string lines) => StreamGeometry.Parse(lines);

    private static string Circle(double x, double y, double radius) => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"M{x - radius},{y} A{radius},{radius} 0 1 1 {x + radius},{y} A{radius},{radius} 0 1 1 {x - radius},{y} Z ");
}
