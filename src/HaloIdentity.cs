using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Amk
{
    // Identity is presentation only. Existing storage paths and file formats keep their names.
    internal static class HaloIdentity
    {
        internal const string Name = "HALO CUT";
        internal const string Edition = "METAL RAGE";
        internal const string Slogan = "EDIT LIKE A GOD.";

        // The owner's latest opening reference uses clean italic lettering and
        // a red bolt on the left. Every element remains native vector/text.
        internal static FrameworkElement CreateWordmark(Brush ink = null)
        {
            var line=new StackPanel {Orientation=Orientation.Horizontal};
            var bolt=new Path {Data=Geometry.Parse("M50,0 L5,63 H29 L14,111 L78,43 H44 Z"),
                Fill=ink ?? new SolidColorBrush(Color.FromRgb(255,36,73)),
                Width=60,Height=86,Stretch=Stretch.Uniform,Margin=new Thickness(0,0,14,0)};
            line.Children.Add(bolt);
            var text=new TextBlock {FontFamily=new FontFamily("Segoe UI"),FontWeight=FontWeights.Bold,
                FontStyle=FontStyles.Italic,FontSize=64,VerticalAlignment=VerticalAlignment.Center};
            text.Foreground=ink ?? new SolidColorBrush(Color.FromRgb(218,218,227));
            text.Inlines.Add(new Run("HALO "));
            text.Inlines.Add(new Run("CUT") {Foreground=ink ?? new SolidColorBrush(Color.FromRgb(255,36,73))});
            line.Children.Add(text);
            var result=new Viewbox {Child=line,Stretch=Stretch.Uniform,IsHitTestVisible=false,Focusable=false};
            AutomationProperties.SetName(result,Name);
            return result;
        }

        internal static ImageSource CreateOpeningReaper(Brush chrome, Brush surface)
        {
            return CreateReaperDrawing(chrome, surface, HaloTheme.HighContrast ? SystemColors.HighlightBrush : new SolidColorBrush(Color.FromRgb(255,36,73)));
        }

        internal static DrawingImage CreateReaperDrawing(Brush ink, Brush surface, Brush accent)
        {
            var drawing=new DrawingGroup();
            var edge=new Pen(ink,3.0) {StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round};
            using(var dc=drawing.Open())
            {
                dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,200,200));
                var halo=new Pen(accent,3.2) {StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
                dc.DrawGeometry(null,halo,Geometry.Parse("M39,51 C-4,50 150,-6 177,13 C193,26 150,43 146,44"));
                dc.DrawGeometry(surface,edge,Geometry.Parse(
                    "M50,84 C50,25 150,25 150,84 V135 L128,153 V187 H73 V153 L50,135 Z"));
                dc.DrawRoundedRectangle(ink,null,new Rect(27,86,17,52),6,6);
                dc.DrawRoundedRectangle(ink,null,new Rect(156,86,17,52),6,6);
                dc.DrawGeometry(accent,null,Geometry.Parse(
                    "M64,103 L96,120 C91,141 64,139 64,122 Z M137,103 L105,120 C110,141 137,139 137,122 Z"));
                dc.DrawGeometry(ink,null,Geometry.Parse("M97,139 L95,152 H99 L100,139 Z M104,139 L104,152 H108 L106,139 Z"));
                dc.DrawLine(edge,new Point(90,169),new Point(90,187));
                dc.DrawLine(edge,new Point(111,169),new Point(111,187));
            }
            drawing.Freeze();
            var result=new DrawingImage(drawing);result.Freeze();return result;
        }

        internal static FrameworkElement CreateMark(Brush ink)
        {
            return CreateMark(ink, ink);
        }

        internal static FrameworkElement CreateMark(Brush ink, Brush accent)
        {
            if (ink == null) throw new ArgumentNullException("ink");
            if (accent == null) throw new ArgumentNullException("accent");
            Canvas canvas = Surface();
            // Original broken halo leaves breathing room at the two lightning tips.
            canvas.Children.Add(Stroke("M 20,11 A 24,24 0 0 0 12,48 M 44,53 A 24,24 0 0 0 52,16", accent, 4));
            canvas.Children.Add(new Path
            {
                Data = Geometry.Parse("M 41,2 L 17,34 L 29,34 L 23,62 L 49,27 L 36,27 Z"),
                Fill = ink
            });
            return Wrap(canvas, Name);
        }

        internal static FrameworkElement CreateReaperGlyph(Brush ink)
        {
            if (ink == null) throw new ArgumentNullException("ink");
            return new HaloReaper { IsHitTestVisible=false, Focusable=false };
        }

        private static Canvas Surface()
        {
            return new Canvas { Width = 64, Height = 64, IsHitTestVisible = false };
        }

        private static Path Stroke(string data, Brush ink, double thickness)
        {
            return new Path
            {
                Data = Geometry.Parse(data), Stroke = ink, StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
        }

        private static FrameworkElement Wrap(Canvas canvas, string name)
        {
            Viewbox result = new Viewbox
            {
                Child = canvas, Stretch = Stretch.Uniform, Focusable = false,
                IsHitTestVisible = false
            };
            AutomationProperties.SetName(result, name);
            return result;
        }
    }
}
