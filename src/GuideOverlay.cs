using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Amk
{
    internal sealed partial class Studio
    {
        Canvas guideCanvas;
        FrameworkElement overlayCard;
        Path guideArrow, guideArrowEdge;
        Rectangle guideMark, guideMarkEdge;
        Rect lastGuideTarget, lastGuideMonitor;
        Size lastGuideArea, lastGuideCard;
        bool guideMeasured;
        Brush guideInk;

        internal FrameworkElement CurrentGuideTarget { get; private set; }
        // Coordinates in GuideLayer, also used by the arrowhead's actual geometry.
        internal Point GuideArrowTip { get; private set; }

        void InitGuideOverlay(FrameworkElement card)
        {
            guideCanvas = C<Canvas>("GuideLayer");
            overlayCard = card;
            guideMarkEdge = new Rectangle { RadiusX = 5, RadiusY = 5, StrokeThickness = 5 };
            guideMark = new Rectangle { RadiusX = 5, RadiusY = 5, StrokeThickness = 2.5 };
            guideArrowEdge = new Path { Stretch = Stretch.None, StrokeThickness = 5, StrokeLineJoin = PenLineJoin.Round };
            guideArrow = new Path { Stretch = Stretch.None, StrokeThickness = 2.5, StrokeLineJoin = PenLineJoin.Round };
            foreach (Shape shape in new Shape[] { guideMarkEdge, guideMark, guideArrowEdge, guideArrow })
            {
                shape.IsHitTestVisible = false;
                shape.Focusable = false;
                guideCanvas.Children.Add(shape);
            }
            guideArrow.Name = "GuideArrow";
            guideMark.Name = "GuideHighlight";
            Window.RegisterName(guideArrow.Name, guideArrow);
            Window.RegisterName(guideMark.Name, guideMark);
            AutomationProperties.SetAutomationId(guideArrow, guideArrow.Name);
            AutomationProperties.SetAutomationId(guideMark, guideMark.Name);
            guideCanvas.Children.Add(card);
            guideCanvas.ClipToBounds = true;
            guideCanvas.Visibility = Visibility.Collapsed;
            guideInk = Brush("#FF97AE");
        }

        void PointGuideAt(FrameworkElement target)
        {
            if (target == null) { HideGuideOverlay(); return; }
            if (CurrentGuideTarget == null)
            {
                guideCanvas.LayoutUpdated += UpdateGuideOverlay;
                Window.Closed += GuideWindowClosed;
                SystemParameters.StaticPropertyChanged += GuideSystemChanged;
            }
            CurrentGuideTarget = target;
            guideMeasured = false;
            guideCanvas.Visibility = Visibility.Visible;
            UpdateGuideOverlay(null, EventArgs.Empty);
        }

        void HideGuideOverlay()
        {
            if (guideCanvas == null || CurrentGuideTarget == null) return;
            CurrentGuideTarget = null;
            guideCanvas.LayoutUpdated -= UpdateGuideOverlay;
            Window.Closed -= GuideWindowClosed;
            SystemParameters.StaticPropertyChanged -= GuideSystemChanged;
            guideCanvas.Visibility = Visibility.Collapsed;
            guideMeasured = false;
        }

        void GuideWindowClosed(object sender, EventArgs e) { HideGuideOverlay(); }
        void GuideSystemChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "HighContrast" && !string.IsNullOrEmpty(e.PropertyName)) return;
            if (Window.Dispatcher.CheckAccess()) UpdateGuideOverlay(null, EventArgs.Empty);
            else if (!Window.Dispatcher.HasShutdownStarted)
                Window.Dispatcher.BeginInvoke(new Action(() => UpdateGuideOverlay(null, EventArgs.Empty)));
        }

        Rect VisibleGuideBounds(FrameworkElement target, Rect canvasBounds)
        {
            if (target == null || !target.IsVisible || !Window.IsAncestorOf(target)) return Rect.Empty;
            Rect result = target.TransformToVisual(guideCanvas).TransformBounds(new Rect(target.RenderSize));
            result.Intersect(canvasBounds);
            var common = VisualTreeHelper.GetParent(guideCanvas);
            for (Visual v = target; v != null && v != common && !result.IsEmpty; v = VisualTreeHelper.GetParent(v) as Visual)
            {
                var element = v as UIElement;
                var clip = VisualTreeHelper.GetClip(v);
                if (clip == null && (element == null || (!element.ClipToBounds && !(element is ScrollContentPresenter)))) continue;
                var transform = v.TransformToVisual(guideCanvas);
                if (clip != null) result.Intersect(transform.TransformBounds(clip.Bounds));
                if (element != null && (element.ClipToBounds || element is ScrollContentPresenter))
                    result.Intersect(transform.TransformBounds(new Rect(element.RenderSize)));
            }
            return result.Width >= 1 && result.Height >= 1 ? result : Rect.Empty;
        }

        void UpdateGuideOverlay(object sender, EventArgs e)
        {
            if (CurrentGuideTarget == null || !guideCanvas.IsVisible) return;
            Size area = guideCanvas.RenderSize;
            const double margin = 8;
            if (area.Width <= 2 * margin || area.Height <= 2 * margin) return;
            double width = Math.Min(292, area.Width - 2 * margin);
            var inspector = C<FrameworkElement>("InspectorPane");
            if (inspector != null && inspector.IsVisible && inspector.ActualWidth >= 214)
                width = Math.Min(width, inspector.ActualWidth - 2 * margin);
            if (overlayCard.Width != width) overlayCard.Width = width;
            overlayCard.Measure(new Size(width, double.PositiveInfinity));
            Size card = overlayCard.DesiredSize;
            var bounds = new Rect(area);
            Rect target = VisibleGuideBounds(CurrentGuideTarget, bounds);
            Rect monitor = VisibleGuideBounds(C<FrameworkElement>("VideoViewport"), bounds);
            var ink = SystemParameters.HighContrast ? SystemColors.HighlightBrush : Settings.Contrast ? Brushes.White : guideInk;
            if (!ReferenceEquals(guideArrow.Stroke, ink))
            {
                guideArrow.Fill = guideArrow.Stroke = guideMark.Stroke = ink;
                var edge = SystemParameters.HighContrast ? SystemColors.WindowBrush : Brushes.Black;
                guideArrowEdge.Stroke = guideArrowEdge.Fill = guideMarkEdge.Stroke = edge;
            }
            if (guideMeasured && target == lastGuideTarget && monitor == lastGuideMonitor &&
                area == lastGuideArea && card == lastGuideCard) return;
            guideMeasured = true;
            lastGuideTarget = target; lastGuideMonitor = monitor;
            lastGuideArea = area; lastGuideCard = card;
            var inner = new Rect(margin, margin, area.Width - 2 * margin, area.Height - 2 * margin);
            Rect balloon = PlaceGuideCard(inner, card, target, monitor);
            Canvas.SetLeft(overlayCard, balloon.X); Canvas.SetTop(overlayCard, balloon.Y);
            var visibility = target.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
            guideArrow.Visibility = guideArrowEdge.Visibility = guideMark.Visibility = guideMarkEdge.Visibility = visibility;
            if (target.IsEmpty) return;
            foreach (var mark in new[] { guideMarkEdge, guideMark })
            {
                Canvas.SetLeft(mark, target.Left); Canvas.SetTop(mark, target.Top);
                mark.Width = target.Width; mark.Height = target.Height;
            }
            Point start, tip;
            GuideEndpoints(balloon, target, out start, out tip);
            GuideArrowTip = tip;
            Vector axis = tip - start;
            if (axis.Length < 0.1) { guideArrow.Visibility = guideArrowEdge.Visibility = Visibility.Collapsed; return; }
            double head = Math.Min(9, axis.Length * .68);
            axis.Normalize();
            Point basePoint = tip - axis * head;
            Vector wing = new Vector(-axis.Y, axis.X) * head * .53;
            var drawing = new StreamGeometry();
            using (var pen = drawing.Open())
            {
                pen.BeginFigure(start, false, false);
                pen.LineTo(basePoint, true, false);
                pen.BeginFigure(tip, true, true);
                pen.LineTo(basePoint + wing, true, false);
                pen.LineTo(basePoint - wing, true, false);
            }
            drawing.Freeze();
            guideArrow.Data = guideArrowEdge.Data = drawing;
        }

        static Rect PlaceGuideCard(Rect inner, Size card, Rect target, Rect monitor)
        {
            // Also offer offset positions on each side. Beside a wide control the middle
            // can obscure the entire monitor while either end leaves it free.
            const double gap = 24;
            Rect anchor = target.IsEmpty ? new Rect(inner.TopRight, new Size(0, 0)) : target;
            Rect padded = anchor;
            padded.Inflate(15, 15);
            Rect best = Rect.Empty;
            double bestScore = double.PositiveInfinity;
            foreach (double alignment in new[] { .5, 0, 1 })
            {
                double x = anchor.X + (anchor.Width - card.Width) * alignment;
                double y = anchor.Y + (anchor.Height - card.Height) * alignment;
                double railX = inner.X + (inner.Width - card.Width) * alignment;
                double railY = inner.Y + (inner.Height - card.Height) * alignment;
                foreach (Point origin in new[] { new Point(x, anchor.Bottom + gap), new Point(x, anchor.Top - card.Height - gap),
                    new Point(anchor.Right + gap, y), new Point(anchor.Left - card.Width - gap, y),
                    new Point(railX, anchor.Bottom + gap), new Point(railX, anchor.Top - card.Height - gap),
                    new Point(anchor.Right + gap, railY), new Point(anchor.Left - card.Width - gap, railY),
                    new Point(x, inner.Top), new Point(x, inner.Bottom-card.Height),
                    new Point(inner.Left, y), new Point(inner.Right-card.Width, y) })
                {
                    var p = new Point(GuideClamp(origin.X, inner.Left, inner.Right - card.Width),
                        GuideClamp(origin.Y, inner.Top, inner.Bottom - card.Height));
                    var box = new Rect(p, card);
                    Point lineStart, tip;
                    GuideEndpoints(box, anchor, out lineStart, out tip);
                    double score = GuideOverlap(box, target) * 1e7 + GuideOverlap(box, padded) * 1e4 +
                        GuideOverlap(box, monitor) * 20 + (tip - lineStart).Length;
                    if (score < bestScore) { bestScore = score; best = box; }
                }
            }
            return best;
        }

        static double GuideClamp(double value, double min, double max)
        {
            return Math.Max(min, Math.Min(value, max));
        }

        static double GuideOverlap(Rect a, Rect b)
        {
            Rect overlap = Rect.Intersect(a, b);
            return overlap.IsEmpty ? 0 : overlap.Width * overlap.Height;
        }

        static void GuideEndpoints(Rect card, Rect anchor, out Point start, out Point tip)
        {
            double cx = card.X + card.Width / 2, cy = card.Y + card.Height / 2;
            double tx = anchor.X + anchor.Width / 2, ty = anchor.Y + anchor.Height / 2;
            double dx = Math.Abs(tx - cx) - (card.Width + anchor.Width) / 2;
            double dy = Math.Abs(ty - cy) - (card.Height + anchor.Height) / 2;
            double insetX = Math.Min(2, anchor.Width / 2), insetY = Math.Min(2, anchor.Height / 2);
            if (dx > dy)
            {
                start = new Point(cx < tx ? card.Right : card.Left, GuideClamp(ty, card.Top + 10, card.Bottom - 10));
                tip = new Point(cx < tx ? anchor.Left + insetX : anchor.Right - insetX,
                    GuideClamp(start.Y, anchor.Top + insetY, anchor.Bottom - insetY));
            }
            else
            {
                start = new Point(GuideClamp(tx, card.Left + 10, card.Right - 10), cy < ty ? card.Bottom : card.Top);
                tip = new Point(GuideClamp(start.X, anchor.Left + insetX, anchor.Right - insetX),
                    cy < ty ? anchor.Top + insetY : anchor.Bottom - insetY);
            }
        }
    }
}
