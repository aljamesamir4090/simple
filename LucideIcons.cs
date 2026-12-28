// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Simple;

/// <summary>
/// Small, local WPF renderer for the Lucide / 21st.dev community icons used by Simple.
/// All icon paths are pure vector geometry so the app has zero runtime font/web dependencies.
/// </summary>
internal static class LucideIcons
{
    private readonly record struct Layer(Geometry Geometry, bool Filled = false);

    public static FrameworkElement Create(string name, double size = 16, Color? color = null, double strokeThickness = 1.85)
    {
        var ink = new SolidColorBrush(color ?? Color.FromRgb(194, 201, 210));
        ink.Freeze();
        var canvas = new Canvas { Width = 24, Height = 24, IsHitTestVisible = false };

        foreach (var layer in GetLayers(name))
        {
            var path = new Path
            {
                Data = layer.Geometry,
                Stroke = layer.Filled ? Brushes.Transparent : ink,
                Fill = layer.Filled ? ink : Brushes.Transparent,
                StrokeThickness = strokeThickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                SnapsToDevicePixels = false
            };
            canvas.Children.Add(path);
        }

        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Child = canvas,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false
        };
    }

    private static IEnumerable<Layer> GetLayers(string name)
    {
        switch (name)
        {
            case "gamepad-2":
                yield return Stroke("M17.32,5 H6.68 a4,4 0 0 0 -3.978,3.59 l-.017,.152 C2.604,9.416 2,14.456 2,16 a3,3 0 0 0 3,3 c1,0 1.5,-.5 2,-1 l1.414,-1.414 A2,2 0 0 1 9.828,16 h4.344 a2,2 0 0 1 1.414,.586 L17,18 c.5,.5 1,1 2,1 a3,3 0 0 0 3,-3 c0,-1.545 -.604,-6.584 -.685,-7.258 q-.01,-.075 -.017,-.151 A4,4 0 0 0 17.32,5");
                yield return Stroke("M6,11 H10 M8,9 V13");
                yield return Dot(15.5, 12, .6);
                yield return Dot(18.5, 10, .6);
                break;

            case "monitor":
                yield return Stroke("M4,3 H20 A2,2 0 0 1 22,5 V15 A2,2 0 0 1 20,17 H4 A2,2 0 0 1 2,15 V5 A2,2 0 0 1 4,3 Z");
                yield return Stroke("M8,21 H16 M12,17 V21");
                break;

            case "cpu":
                yield return Stroke("M12,2 V4 M17,2 V4 M7,2 V4 M12,20 V22 M17,20 V22 M7,20 V22 M2,12 H4 M2,17 H4 M2,7 H4 M20,12 H22 M20,17 H22 M20,7 H22");
                yield return Stroke("M6,4 H18 A2,2 0 0 1 20,6 V18 A2,2 0 0 1 18,20 H6 A2,2 0 0 1 4,18 V6 A2,2 0 0 1 6,4 Z");
                yield return Stroke("M9,8 H15 A1,1 0 0 1 16,9 V15 A1,1 0 0 1 15,16 H9 A1,1 0 0 1 8,15 V9 A1,1 0 0 1 9,8 Z");
                break;

            case "settings":
                yield return Stroke("M9.671,4.136 a2.34,2.34 0 0 1 4.659,0 2.34,2.34 0 0 0 3.319,1.915 2.34,2.34 0 0 1 2.33,4.033 2.34,2.34 0 0 0 0,3.831 2.34,2.34 0 0 1 -2.33,4.033 2.34,2.34 0 0 0 -3.319,1.915 2.34,2.34 0 0 1 -4.659,0 2.34,2.34 0 0 0 -3.32,-1.915 2.34,2.34 0 0 1 -2.33,-4.033 2.34,2.34 0 0 0 0,-3.831 A2.34,2.34 0 0 1 6.35,6.051 a2.34,2.34 0 0 0 3.319,-1.915");
                yield return new Layer(new EllipseGeometry(new Point(12, 12), 3, 3));
                break;

            case "palette":
                yield return Stroke("M12,22 a1,1 0 0 1 0,-20 10,9 0 0 1 10,9 5,5 0 0 1 -5,5 h-2.25 a1.75,1.75 0 0 0 -1.4,2.8 l.3,.4 a1.75,1.75 0 0 1 -1.4,2.8 Z");
                yield return Dot(13.5, 6.5, .65);
                yield return Dot(17.5, 10.5, .65);
                yield return Dot(6.5, 12.5, .65);
                yield return Dot(8.5, 7.5, .65);
                break;

            case "video":
                yield return Stroke("M4,6 H14 A2,2 0 0 1 16,8 V16 A2,2 0 0 1 14,18 H4 A2,2 0 0 1 2,16 V8 A2,2 0 0 1 4,6 Z");
                yield return Stroke("M16,10.5 L20.5,7.5 A.5,.5 0 0 1 21,8 V16 A.5,.5 0 0 1 20.5,16.5 L16,13.5");
                break;

            case "info":
                yield return new Layer(new EllipseGeometry(new Point(12, 12), 10, 10));
                yield return Stroke("M12,16 V12 M12,8 H12.01");
                break;

            case "house":
                yield return Stroke("M15,21 V13 A1,1 0 0 0 14,12 H10 A1,1 0 0 0 9,13 V21");
                yield return Stroke("M3,10 A2,2 0 0 1 3.709,8.472 L10.709,2.472 A2,2 0 0 1 13.291,2.472 L20.291,8.472 A2,2 0 0 1 21,10 V19 A2,2 0 0 1 19,21 H5 A2,2 0 0 1 3,19 Z");
                break;

            case "search":
                yield return Stroke("M21,21 L16.66,16.66");
                yield return new Layer(new EllipseGeometry(new Point(11, 11), 8, 8));
                break;

            case "chevron-down":
                yield return Stroke("M6,9 L12,15 L18,9");
                break;

            case "check":
                yield return Stroke("M20,6 L9,17 L4,12");
                break;

            case "check-circle":
                yield return new Layer(new EllipseGeometry(new Point(12, 12), 10, 10));
                yield return Stroke("M8,12 L11,15 L16,9");
                break;

            case "triangle-alert":
                yield return Stroke("M10.3,3.9 L2.7,17.1 A2,2 0 0 0 4.4,20 H19.6 A2,2 0 0 0 21.3,17.1 L13.7,3.9 A2,2 0 0 0 10.3,3.9 Z");
                yield return Stroke("M12,9 V13 M12,17 H12.01");
                break;

            case "x":
                yield return Stroke("M18,6 L6,18 M6,6 L18,18");
                break;

            case "play":
                yield return Stroke("M6,4 L20,12 L6,20 Z");
                break;

            case "activity":
                yield return Stroke("M22,12 H18 L15,21 L9,3 L6,12 H2");
                break;

            case "gauge":
                yield return Stroke("M12,14 L16,10");
                yield return Stroke("M3.34,19 A10,10 0 1 1 20.66,19");
                break;

            case "layers":
                yield return Stroke("M12,2 L2,7 L12,12 L22,7 Z");
                yield return Stroke("M2,17 L12,22 L22,17");
                yield return Stroke("M2,12 L12,17 L22,12");
                break;

            case "folder-open":
                yield return Stroke("M6,14 L7.5,8.5 A2,2 0 0 1 9.4,7 H20 A2,2 0 0 1 21.9,9.5 L20.1,16.5 A2,2 0 0 1 18.2,18 H4 A2,2 0 0 1 2,16 V6 A2,2 0 0 1 4,4 H9 L11,7");
                break;

            case "refresh-cw":
                yield return Stroke("M21,12 A9,9 0 1 1 18.36,5.64 L21,8");
                yield return Stroke("M21,3 V8 H16");
                break;

            case "shield-check":
                yield return Stroke("M12,22 S20,18 20,12 V5 L12,2 L4,5 V12 C4,18 12,22 12,22 Z");
                yield return Stroke("M9,12 L11,14 L15,10");
                break;

            case "sliders":
                yield return Stroke("M4,21 V14 M4,10 V3 M12,21 V12 M12,8 V3 M20,21 V16 M20,12 V3");
                yield return Stroke("M1,14 H7 M9,8 H15 M17,16 H23");
                break;

            case "hard-drive":
                yield return Stroke("M22,12 H2");
                yield return Stroke("M5.45,5.11 L2,12 V18 A2,2 0 0 0 4,20 H20 A2,2 0 0 0 22,18 V12 L18.55,5.11 A2,2 0 0 0 16.76,4 H7.24 A2,2 0 0 0 5.45,5.11 Z");
                yield return Dot(6, 16, .65);
                yield return Dot(10, 16, .65);
                break;

            case "radio":
                yield return Stroke("M4.9,19.1 C1,15.2 1,8.8 4.9,4.9");
                yield return Stroke("M7.8,16.2 C5.5,13.9 5.5,10.1 7.8,7.8");
                yield return Dot(12, 12, 1.5);
                yield return Stroke("M16.2,7.8 C18.5,10.1 18.5,13.9 16.2,16.2");
                yield return Stroke("M19.1,4.9 C23,8.8 23,15.2 19.1,19.1");
                break;

            case "power":
                yield return Stroke("M12,2 V12");
                yield return Stroke("M18.36,6.64 A9,9 0 1 1 5.64,6.64");
                break;

            case "more-horizontal":
                yield return Dot(5, 12, 1.25);
                yield return Dot(12, 12, 1.25);
                yield return Dot(19, 12, 1.25);
                break;

            case "smartphone":
                yield return Stroke("M7,2 H17 A2,2 0 0 1 19,4 V20 A2,2 0 0 1 17,22 H7 A2,2 0 0 1 5,20 V4 A2,2 0 0 1 7,2 Z");
                yield return Dot(12, 18, .75);
                break;

            case "keyboard":
                yield return Stroke("M4,4 H20 A2,2 0 0 1 22,6 V18 A2,2 0 0 1 20,20 H4 A2,2 0 0 1 2,18 V6 A2,2 0 0 1 4,4 Z");
                yield return Stroke("M6,8 H6.01 M10,8 H10.01 M14,8 H14.01 M18,8 H18.01 M8,12 H8.01 M12,12 H12.01 M16,12 H16.01 M7,16 H17");
                break;

            case "volume-2":
                yield return Stroke("M11,5 L6,9 H2 V15 H6 L11,19 Z");
                yield return Stroke("M15.54,8.46 A5,5 0 0 1 15.54,15.54");
                yield return Stroke("M19.07,4.93 A10,10 0 0 1 19.07,19.07");
                break;

            case "mic":
                yield return Stroke("M12,2 A3,3 0 0 0 9,5 V12 A3,3 0 0 0 15,12 V5 A3,3 0 0 0 12,2 Z");
                yield return Stroke("M19,10 V12 A7,7 0 0 1 5,12 V10");
                yield return Stroke("M12,19 V22 M8,22 H16");
                break;

            case "sparkles":
                yield return Stroke("M12,3 L14.1,8.9 L20,11 L14.1,13.1 L12,19 L9.9,13.1 L4,11 L9.9,8.9 Z");
                yield return Stroke("M19,3 V6 M17.5,4.5 H20.5");
                yield return Stroke("M5,17 V19.5 M3.75,18.25 H6.25");
                break;

            case "bell":
                yield return Stroke("M18,8 A6,6 0 0 0 6,8 C6,15 3,17 3,17 H21 C21,17 18,15 18,8");
                yield return Stroke("M13.73,21 A2,2 0 0 1 10.27,21");
                break;

            case "zap":
                yield return Stroke("M13,2 L3,14 H12 L11,22 L21,10 H12 L13,2 Z");
                break;

            case "camera":
                yield return Stroke("M23,19 A2,2 0 0 1 21,21 H3 A2,2 0 0 1 1,19 V8 A2,2 0 0 1 3,6 H7 L9,3 H15 L17,6 H21 A2,2 0 0 1 23,8 Z");
                yield return new Layer(new EllipseGeometry(new Point(12, 13), 4, 4));
                break;

            default:
                yield return new Layer(new EllipseGeometry(new Point(12, 12), 10, 10));
                yield return Stroke("M12,16 V12 M12,8 H12.01");
                break;
        }
    }

    private static Layer Stroke(string data) => new(Geometry.Parse(data));

    private static Layer Dot(double x, double y, double radius) =>
        new(new EllipseGeometry(new Point(x, y), radius, radius), Filled: true);
}
