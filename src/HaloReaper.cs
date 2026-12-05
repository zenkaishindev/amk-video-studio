using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Amk
{
    // One approved drawing, split into cached layers only for motion.
    // A single phase clock per visible instance; one weak, shared occasional scheduler.
    internal sealed class HaloReaper : FrameworkElement
    {
        internal const int GlitchMilliseconds = 340;
        internal const int InteractionCooldownMilliseconds = 2000;
        internal const int IdleMilliseconds = 3400;
        internal static readonly DependencyProperty GlitchPhaseProperty = DependencyProperty.Register(
            "GlitchPhase",typeof(double),typeof(HaloReaper),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
        internal static readonly DependencyProperty IdlePhaseProperty = DependencyProperty.Register(
            "IdlePhase",typeof(double),typeof(HaloReaper),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
        static DrawingImage approved;
        static readonly List<WeakReference> occasional = new List<WeakReference>();
        static DispatcherTimer occasionalTimer;
        static WeakReference activeGlitch;
        static int sequence;
        readonly Stopwatch cooldown = new Stopwatch();
        readonly int phaseSeed = ++sequence;
        DrawingImage normal, red, cyan, body, halo, phones, phoneHighlight, bodyGlow, haloGlow, phoneGlow;
        Geometry bands, outsideBands;
        Window owner;
        ScrollViewer viewport;
        bool subscribed, motionEnabled=true, idleEnabled=true, occasionalEnabled=true;
        DateTime nextGlitch;
        internal bool IsGlitching { get; private set; }
        internal int GlitchRuns { get; private set; }
        internal bool IsIdleAnimating { get; private set; }
        internal bool AreAnimationsRunning { get { return IsGlitching || IsIdleAnimating; } }
        internal bool AutoGlitchOnEntrance { get; set; }
        internal bool MotionEnabled { get { return motionEnabled; } set { motionEnabled=value; RefreshMotion(); } }
        internal bool IdleEnabled { get { return idleEnabled; } set { idleEnabled=value; RefreshMotion(); } }
        internal bool OccasionalGlitchEnabled { get { return occasionalEnabled; } set { occasionalEnabled=value; RefreshMotion(); } }

        internal HaloReaper()
        {
            ClipToBounds=true;SnapsToDevicePixels=true;Focusable=true;Cursor=Cursors.Hand;AutoGlitchOnEntrance=true;
            AutomationProperties.SetName(this,"REAPER · animação do mascote");
            AutomationProperties.SetHelpText(this,"Passe o ponteiro ou pressione Enter para destacar o REAPER. Movimento reduzido desativa as animações.");
            ToolTip="REAPER";
            Loaded+=OnLoaded;Unloaded+=OnUnloaded;
            IsVisibleChanged+=delegate {
                RefreshMotion();
                if(IsLoaded && IsVisible && AutoGlitchOnEntrance) TryGlitch();
            };
            SizeChanged+=delegate { if(IsLoaded) RefreshMotion(); };
            MouseEnter+=delegate { TryGlitch(); };
            GotKeyboardFocus+=delegate { TryGlitch();InvalidateVisual(); };
            LostKeyboardFocus+=delegate { InvalidateVisual(); };
            KeyDown+=delegate(object sender,KeyEventArgs args) {
                if(args.Key==Key.Enter || args.Key==Key.Space) { TryGlitch();args.Handled=true; }
            };
            BuildDrawing();
        }

        static DrawingImage ApprovedDrawing()
        {
            if(approved!=null) return approved;
            using(var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("Reaper.xaml"))
            {
                if(resource==null) throw new InvalidOperationException("Desenho aprovado do REAPER não encontrado.");
                approved=(DrawingImage)XamlReader.Load(resource);
                var group=approved.Drawing as DrawingGroup;
                if(group==null || group.Children.Count!=9)
                    throw new InvalidOperationException("Estrutura do desenho aprovado do REAPER divergente.");
                approved.Freeze();
            }
            return approved;
        }

        static DrawingImage Tint(DrawingImage source,Brush ink,Brush surface,Brush accent)
        {
            var group=(DrawingGroup)source.Drawing.Clone();
            for(int i=1;i<group.Children.Count;i++)
            {
                var drawing=(GeometryDrawing)group.Children[i];
                if(i==1) drawing.Pen.Brush=accent;
                else if(i==2) { drawing.Brush=surface;drawing.Pen.Brush=ink; }
                else {
                    drawing.Brush=i==5?accent:ink;
                    if(drawing.Pen!=null) drawing.Pen.Brush=ink;
                }
            }
            group.Freeze();var image=new DrawingImage(group);image.Freeze();return image;
        }
        static DrawingImage Layer(DrawingImage source,params int[] indices)
        {
            var sourceGroup=(DrawingGroup)source.Drawing;
            var group=new DrawingGroup();
            group.Children.Add(sourceGroup.Children[0]); // fixed 200x200 transparent bounds
            foreach(int index in indices) group.Children.Add(sourceGroup.Children[index]);
            group.Freeze();var image=new DrawingImage(group);image.Freeze();return image;
        }
        static DrawingImage Glow(DrawingImage source,params int[] indices)
        {
            var from=(DrawingGroup)source.Drawing;var group=new DrawingGroup();
            group.Children.Add(from.Children[0]);
            foreach(int index in indices)
            {
                var original=(GeometryDrawing)from.Children[index];
                foreach(double width in new[]{17d,9d})
                {
                    var color=Color.FromArgb(width>12?(byte)48:(byte)88,255,36,73);
                    var pen=new Pen(new SolidColorBrush(color),width) {
                        StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round
                    };
                    group.Children.Add(new GeometryDrawing(null,pen,original.Geometry));
                }
            }
            group.Freeze();var image=new DrawingImage(group);image.Freeze();return image;
        }
        void BuildDrawing()
        {
            var source=ApprovedDrawing();
            Brush ink=HaloTheme.HighContrast?SystemColors.WindowTextBrush:new SolidColorBrush(Color.FromRgb(218,218,227));
            Brush accent=HaloTheme.HighContrast?SystemColors.HighlightBrush:new SolidColorBrush(Color.FromRgb(255,36,73));
            Brush surface=HaloTheme.HighContrast?SystemColors.WindowBrush:new SolidColorBrush(Color.FromRgb(9,9,13));
            normal=HaloTheme.HighContrast?Tint(source,ink,surface,accent):source;
            red=Tint(source,accent,surface,accent);
            var separation=new SolidColorBrush(Color.FromRgb(178,138,255));
            cyan=Tint(source,separation,surface,separation);
            body=Layer(normal,2,5,6,7,8);halo=Layer(normal,1);phones=Layer(normal,3,4);
            phoneHighlight=Layer(Tint(source,Brushes.White,surface,accent),3,4);
            bodyGlow=Glow(normal,2,5);haloGlow=Glow(normal,1);phoneGlow=Glow(normal,3,4);
            var cuts=new GeometryGroup();
            cuts.Children.Add(new RectangleGeometry(new Rect(0,73,200,13)));
            cuts.Children.Add(new RectangleGeometry(new Rect(0,108,200,19)));
            cuts.Children.Add(new RectangleGeometry(new Rect(0,153,200,9)));
            cuts.Freeze();bands=cuts;
            outsideBands=new CombinedGeometry(GeometryCombineMode.Exclude,new RectangleGeometry(new Rect(0,0,200,200)),cuts);
            outsideBands.Freeze();InvalidateVisual();
        }
        bool CanAnimate
        {
            get
            {
                if(!motionEnabled || HaloTheme.ReducedMotion || !IsLoaded || !IsVisible ||
                    ActualWidth<=0 || ActualHeight<=0 || (owner!=null && owner.WindowState==WindowState.Minimized)) return false;
                if(viewport!=null)
                {
                    try {
                        var box=TransformToAncestor(viewport).TransformBounds(new Rect(RenderSize));
                        if(!box.IntersectsWith(new Rect(0,0,viewport.ActualWidth,viewport.ActualHeight))) return false;
                    }
                    catch(InvalidOperationException) { return false; }
                }
                return true;
            }
        }
        void OnLoaded(object sender,RoutedEventArgs args)
        {
            if(!subscribed) { HaloTheme.Changed+=OnThemeChanged;subscribed=true; }
            owner=Window.GetWindow(this);
            if(owner!=null) { owner.StateChanged+=OnWindowState;owner.Closed+=OnOwnerClosed; }
            for(DependencyObject node=VisualTreeHelper.GetParent(this);node!=null;node=VisualTreeHelper.GetParent(node))
                if(node is ScrollViewer) { viewport=(ScrollViewer)node;viewport.ScrollChanged+=OnScroll;break; }
            BuildDrawing();RefreshMotion();
            if(AutoGlitchOnEntrance) TryGlitch();
        }
        void OnUnloaded(object sender,RoutedEventArgs args)
        {
            StopMotion();
            if(subscribed) { HaloTheme.Changed-=OnThemeChanged;subscribed=false; }
            if(owner!=null) { owner.StateChanged-=OnWindowState;owner.Closed-=OnOwnerClosed;owner=null; }
            if(viewport!=null) { viewport.ScrollChanged-=OnScroll;viewport=null; }
        }
        void OnScroll(object sender,ScrollChangedEventArgs args) { RefreshMotion(); }
        void OnThemeChanged(object sender,EventArgs args) { BuildDrawing();RefreshMotion(); }
        void OnWindowState(object sender,EventArgs args) { RefreshMotion(); }
        void OnOwnerClosed(object sender,EventArgs args) { OnUnloaded(sender,null); }

        void RefreshMotion()
        {
            if(!CanAnimate) { StopMotion();return; }
            if(idleEnabled && !IsIdleAnimating)
            {
                var animation=new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(IdleMilliseconds)) {
                    RepeatBehavior=RepeatBehavior.Forever
                };
                Timeline.SetDesiredFrameRate(animation,30);
                BeginAnimation(IdlePhaseProperty,animation,HandoffBehavior.SnapshotAndReplace);
                IsIdleAnimating=true;
            }
            else if(!idleEnabled && IsIdleAnimating)
            {
                BeginAnimation(IdlePhaseProperty,null);SetValue(IdlePhaseProperty,0d);IsIdleAnimating=false;
            }
            if(occasionalEnabled) RegisterOccasional();else UnregisterOccasional();
            InvalidateVisual();
        }

        void RegisterOccasional()
        {
            foreach(var reference in occasional) if(ReferenceEquals(reference.Target,this)) return;
            nextGlitch=DateTime.UtcNow.AddSeconds(6+phaseSeed%4);
            occasional.Add(new WeakReference(this));
            if(occasionalTimer==null) {
                occasionalTimer=new DispatcherTimer(DispatcherPriority.Background) { Interval=TimeSpan.FromSeconds(1) };
                occasionalTimer.Tick+=OccasionalTick;
            }
            occasionalTimer.Start();
        }
        void UnregisterOccasional()
        {
            for(int i=occasional.Count-1;i>=0;i--)
                if(!occasional[i].IsAlive || ReferenceEquals(occasional[i].Target,this)) occasional.RemoveAt(i);
            if(occasional.Count==0 && occasionalTimer!=null) occasionalTimer.Stop();
        }
        static void OccasionalTick(object sender,EventArgs args)
        {
            bool fired=false;
            for(int i=occasional.Count-1;i>=0;i--)
            {
                var reaper=occasional[i].Target as HaloReaper;
                if(reaper==null || !reaper.CanAnimate || !reaper.occasionalEnabled) { occasional.RemoveAt(i);continue; }
                if(!fired && DateTime.UtcNow>=reaper.nextGlitch) {
                    if(reaper.TryGlitch()) fired=true;
                    reaper.nextGlitch=DateTime.UtcNow.AddSeconds(8+reaper.phaseSeed%4);
                }
            }
            if(occasional.Count==0) occasionalTimer.Stop();
        }

        internal bool TryGlitch()
        {
            var other=activeGlitch==null?null:activeGlitch.Target as HaloReaper;
            if(!CanAnimate || (other!=null && other.IsGlitching) || IsGlitching ||
                (cooldown.IsRunning && cooldown.ElapsedMilliseconds<InteractionCooldownMilliseconds)) return false;
            cooldown.Restart();IsGlitching=true;GlitchRuns++;activeGlitch=new WeakReference(this);
            var animation=new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(GlitchMilliseconds)) { FillBehavior=FillBehavior.Stop };
            Timeline.SetDesiredFrameRate(animation,30);
            animation.Completed+=delegate { FinishGlitch(); };
            BeginAnimation(GlitchPhaseProperty,animation,HandoffBehavior.SnapshotAndReplace);
            nextGlitch=DateTime.UtcNow.AddSeconds(8+phaseSeed%4);
            return true;
        }
        void FinishGlitch()
        {
            BeginAnimation(GlitchPhaseProperty,null);SetValue(GlitchPhaseProperty,0d);IsGlitching=false;
            if(activeGlitch!=null && ReferenceEquals(activeGlitch.Target,this)) activeGlitch=null;
        }
        internal void StopMotion()
        {
            FinishGlitch();
            BeginAnimation(IdlePhaseProperty,null);SetValue(IdlePhaseProperty,0d);IsIdleAnimating=false;
            UnregisterOccasional();InvalidateVisual();
        }
        protected override Size MeasureOverride(Size available)
        {
            return new Size(double.IsInfinity(available.Width)?48:Math.Min(200,available.Width),
                double.IsInfinity(available.Height)?48:Math.Min(200,available.Height));
        }

        void DrawLiving(DrawingContext dc,Rect canvas)
        {
            if(!IsIdleAnimating || HaloTheme.HighContrast) { dc.DrawImage(normal,canvas);return; }
            double progress=(double)GetValue(IdlePhaseProperty);
            double phase=progress*Math.PI*2;
            double pulse=.5+.5*Math.Sin(phase);
            dc.PushTransform(new ScaleTransform(1+.024*Math.Sin(phase),1+.024*Math.Sin(phase),100,100));
            dc.PushOpacity(.6+.4*pulse);dc.DrawImage(bodyGlow,canvas);dc.Pop();
            dc.DrawImage(body,canvas);
            dc.PushOpacity(.55+.45*pulse);dc.DrawImage(phoneGlow,canvas);dc.Pop();
            dc.DrawImage(phones,canvas);
            dc.PushOpacity(.08+.2*pulse);dc.DrawImage(phoneHighlight,canvas);dc.Pop();
            // A moving light sweep follows the original headphone silhouettes.
            dc.PushClip(new RectangleGeometry(new Rect(20,82+progress*60,160,11)));
            dc.PushOpacity(Math.Sin(progress*Math.PI)*.65);dc.DrawImage(phoneHighlight,canvas);dc.Pop();dc.Pop();
            dc.PushTransform(new RotateTransform(Math.Sin(phase)*4.0,100,35));
            dc.PushTransform(new TranslateTransform(0,Math.Sin(phase)*3.2));
            dc.PushOpacity(.75+.25*pulse);dc.DrawImage(haloGlow,canvas);dc.Pop();
            dc.DrawImage(halo,canvas);dc.Pop();dc.Pop();dc.Pop();
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double side=Math.Min(ActualWidth,ActualHeight);
            if(side<=0 || normal==null) return;
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
            dc.PushTransform(new TranslateTransform((ActualWidth-side)/2,(ActualHeight-side)/2));
            dc.PushTransform(new ScaleTransform(side/200,side/200));
            var canvas=new Rect(0,0,200,200);
            double phase=(double)GetValue(GlitchPhaseProperty);
            bool glitch=IsGlitching && phase>.05 && phase<.93;
            if(glitch)
            {
                double flicker=(phase>.23&&phase<.3)?.72:(phase>.56&&phase<.64)?.84:1;
                dc.PushOpacity(flicker);
                dc.PushClip(outsideBands);DrawLiving(dc,canvas);dc.Pop();
                dc.PushClip(bands);
                double amount=phase<.22?13:phase<.4?-14:phase<.58?9:phase<.76?-10:3;
                dc.PushOpacity(.65);dc.DrawImage(red,new Rect(amount-3,0,200,200));dc.Pop();
                dc.PushOpacity(.5);dc.DrawImage(cyan,new Rect(-amount*.55+2,0,200,200));dc.Pop();
                dc.DrawImage(normal,new Rect(amount*.65,0,200,200));
                dc.Pop();dc.Pop();
            }
            else DrawLiving(dc,canvas);
            if(IsKeyboardFocused)
                dc.DrawRoundedRectangle(null,new Pen(HaloTheme.HighContrast?SystemColors.WindowTextBrush:
                    new SolidColorBrush(Color.FromRgb(178,138,255)),1.6),new Rect(1,1,198,198),7,7);
            dc.Pop();dc.Pop();
        }
    }
}
