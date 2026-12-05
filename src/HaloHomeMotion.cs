using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Amk
{
    // The combustion sequence carries the silhouette. Only the occupied angle and
    // the legibility area in the center are masked.
    internal sealed class HaloStorageRing : FrameworkElement
    {
        const double ReferenceSide = 236;
        const double ReferenceRadius = 75.52;
        const double ReferenceBandThickness = 16;
        const double ClearCenter = 63;
        const double CenterFeatherOuter = 66;
        const double PlumeNearRadius = 82;
        const double PlumeFarRadius = 110;
        const double CoreTaperRadians = Math.PI * 7 / 180;
        const double PlumeTaperRadians = Math.PI * 14 / 180;
        const double TrackThickness = 4;
        static readonly Brush trackBrush = FrozenBrush(Color.FromRgb(39,39,48));
        internal static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
            "Phase",typeof(double),typeof(HaloStorageRing),new FrameworkPropertyMetadata(0d,PhaseChanged));
        HaloFireAnimation fire;
        Window owner;
        ScrollViewer viewport;
        bool requested,subscribed;
        TimeSpan? renderingOrigin;
        int lastFrame=-1;
        Geometry usageArc,trackGeometry;
        double arcWidth=-1,arcHeight=-1,arcUsage=double.NaN;
        double trackWidth=-1,trackHeight=-1;
        double maskUsage=double.NaN;
        BitmapSource fireMask;
        ImageBrush fireMaskBrush;
        Rect maskBounds=Rect.Empty;

        internal double Usage { get; set; }
        internal bool IsAnimating { get; private set; }
        internal bool HasLoadedFire { get { return fire!=null; } }
        internal bool LoadFailed { get; private set; }
        internal string LastLoadError { get; private set; }
        internal int FireFrameCount { get { return fire==null?0:fire.FrameCount; } }
        internal int FireDurationMilliseconds { get { return fire==null?0:fire.TotalMilliseconds; } }
        internal int CurrentFrameIndex { get { return fire==null?0:fire.FrameIndex((double)GetValue(PhaseProperty)); } }
        internal int FireMaskBuildCount { get; private set; }
        internal BitmapSource FireMask { get { return fireMask; } }
        internal Geometry FireClip { get { return usageArc; } }
        internal double BandThicknessDips { get { return Math.Min(ActualWidth,ActualHeight)*ReferenceBandThickness/ReferenceSide; } }
        internal double BandInnerRadiusDips { get { return Math.Min(ActualWidth,ActualHeight)*.32-BandThicknessDips/2; } }
        internal double BandOuterRadiusDips { get { return Math.Min(ActualWidth,ActualHeight)*.32+BandThicknessDips/2; } }
        internal Rect FireBounds
        {
            get {
                double side=Math.Min(ActualWidth,ActualHeight);
                if(fire==null || side<=0)return Rect.Empty;
                double scale=side*.32/fire.BaseRadius;
                return new Rect(ActualWidth/2-fire.CenterX*scale,ActualHeight/2-fire.CenterY*scale,
                    fire.Width*scale,fire.Height*scale);
            }
        }

        static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
        static double Fraction(double value) { return !Finite(value) || value<0?-1:Math.Min(1,value); }
        static double Smooth(double lower,double upper,double value)
        {
            double t=Math.Max(0,Math.Min(1,(value-lower)/(upper-lower)));
            return t*t*(3-2*t);
        }
        static Brush FrozenBrush(Color color)
        {
            var brush=new SolidColorBrush(color);brush.Freeze();return brush;
        }
        internal void SetUsage(double value)
        {
            double next=Fraction(value);
            if(next!=Usage){Usage=next;usageArc=null;fireMask=null;fireMaskBrush=null;}
            RefreshMotion();InvalidateVisual();
        }
        internal void SetMotion(bool active) { requested=active;RefreshMotion(); }

        internal HaloStorageRing()
        {
            Usage=-1;IsHitTestVisible=false;Focusable=false;
            Loaded+=OnLoaded;Unloaded+=OnUnloaded;
            IsVisibleChanged+=delegate { RefreshMotion(); };
            SizeChanged+=delegate { usageArc=null;trackGeometry=null;fireMaskBrush=null;RefreshMotion(); };
            StartFireLoad();
        }

        void StartFireLoad()
        {
            // Decode once on an MTA worker, never in the startup/UI path.
            // The shared fault is observed even if this control has been closed.
            var weak=new WeakReference(this);
            HaloFireAnimation.LoadSharedAsync().ContinueWith(delegate(Task<HaloFireAnimation> result) {
                Exception error=result.IsFaulted?result.Exception.GetBaseException():null;
                var ring=weak.Target as HaloStorageRing;
                if(ring==null || ring.Dispatcher.HasShutdownStarted || ring.Dispatcher.HasShutdownFinished)return;
                try {
                    ring.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate {
                        var current=weak.Target as HaloStorageRing;if(current==null)return;
                        if(result.Status==TaskStatus.RanToCompletion)current.fire=result.Result;
                        else {
                            current.LoadFailed=true;
                            error=error??new InvalidDataException("Carregamento da chama cancelado.");
                            current.LastLoadError=error.GetType().Name+": "+error.Message;
                            try { Diagnostics.Failure("home","storage_fire_load",error); }
                            catch(Exception loggingError) { System.Diagnostics.Trace.WriteLine(loggingError.GetType().Name+": falha ao registrar animação de armazenamento."); }
                        }
                        current.RefreshMotion();current.InvalidateVisual();
                    }));
                } catch(InvalidOperationException) { /* Dispatcher terminou durante o fechamento. */ }
            },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }

        static void PhaseChanged(DependencyObject sender,DependencyPropertyChangedEventArgs args)
        {
            var ring=(HaloStorageRing)sender;
            int frame=ring.CurrentFrameIndex;
            // WPF samples the animation's current frame. Repaints reuse the
            // cached image and mask, and repeated indices need no invalidation.
            if(frame!=ring.lastFrame){ring.lastFrame=frame;ring.InvalidateVisual();}
        }
        void OnLoaded(object sender,RoutedEventArgs args)
        {
            if(subscribed)return;
            subscribed=true;owner=Window.GetWindow(this);
            DependencyObject node=VisualTreeHelper.GetParent(this);
            while(node!=null){viewport=node as ScrollViewer;if(viewport!=null)break;node=VisualTreeHelper.GetParent(node);}
            if(owner!=null){owner.StateChanged+=OnActivity;owner.Closed+=OnClosed;}
            if(viewport!=null)viewport.ScrollChanged+=OnScroll;
            HaloTheme.Changed+=OnActivity;RefreshMotion();
        }
        void OnUnloaded(object sender,RoutedEventArgs args)
        {
            if(owner!=null){owner.StateChanged-=OnActivity;owner.Closed-=OnClosed;}
            if(viewport!=null)viewport.ScrollChanged-=OnScroll;
            if(subscribed)HaloTheme.Changed-=OnActivity;
            owner=null;viewport=null;subscribed=false;StopMotion();
        }
        void OnClosed(object sender,EventArgs args) { OnUnloaded(sender,null); }
        void OnActivity(object sender,EventArgs args) { trackGeometry=null;RefreshMotion();InvalidateVisual(); }
        void OnScroll(object sender,ScrollChangedEventArgs args) { RefreshMotion(); }
        bool InViewport
        {
            get {
                if(viewport==null)return true;
                if(ActualWidth<=0 || ActualHeight<=0)return false;
                try {
                    Rect bounds=TransformToAncestor(viewport).TransformBounds(new Rect(RenderSize));
                    return bounds.IntersectsWith(new Rect(0,0,viewport.ActualWidth,viewport.ActualHeight));
                } catch(InvalidOperationException){return false;}
            }
        }
        void RefreshMotion()
        {
            bool active=fire!=null && requested && IsLoaded && IsVisible && Fraction(Usage)>0 &&
                !HaloTheme.ReducedMotion && !HaloTheme.HighContrast && owner!=null &&
                owner.WindowState!=WindowState.Minimized && InViewport;
            if(active==IsAnimating)return;
            StopMotion();if(!active)return;
            IsAnimating=true;lastFrame=CurrentFrameIndex;
            renderingOrigin=null;
            CompositionTarget.Rendering+=OnRendering;
        }
        void OnRendering(object sender,EventArgs args)
        {
            var sample=args as RenderingEventArgs;
            if(!IsAnimating || fire==null || sample==null)return;
            TimeSpan now=sample.RenderingTime;
            if(!renderingOrigin.HasValue || now<renderingOrigin.Value)renderingOrigin=now;
            double milliseconds=(now-renderingOrigin.Value).TotalMilliseconds;
            double phase=(milliseconds%fire.TotalMilliseconds)/fire.TotalMilliseconds;
            if(fire.FrameIndex(phase)!=lastFrame)SetValue(PhaseProperty,phase);
        }
        void StopMotion()
        {
            if(IsAnimating)CompositionTarget.Rendering-=OnRendering;
            IsAnimating=false;renderingOrigin=null;SetValue(PhaseProperty,0d);
            lastFrame=-1;InvalidateVisual();
        }

        static Geometry AnnularSector(Point center,double inner,double outer,double fraction)
        {
            var geometry=new StreamGeometry { FillRule=FillRule.EvenOdd };
            if(fraction>0)using(var context=geometry.Open()) {
                var outerStart=new Point(center.X,center.Y-outer);
                var innerStart=new Point(center.X,center.Y-inner);
                if(fraction>=1) {
                    // Two closed circles form one donut; no endpoint cap or seam.
                    context.BeginFigure(outerStart,true,true);
                    context.ArcTo(new Point(center.X,center.Y+outer),new Size(outer,outer),0,false,SweepDirection.Clockwise,true,false);
                    context.ArcTo(outerStart,new Size(outer,outer),0,false,SweepDirection.Clockwise,true,false);
                    context.BeginFigure(innerStart,true,true);
                    context.ArcTo(new Point(center.X,center.Y+inner),new Size(inner,inner),0,false,SweepDirection.Counterclockwise,true,false);
                    context.ArcTo(innerStart,new Size(inner,inner),0,false,SweepDirection.Counterclockwise,true,false);
                } else {
                    double angle=fraction*Math.PI*2-Math.PI/2;
                    var outerEnd=new Point(center.X+outer*Math.Cos(angle),center.Y+outer*Math.Sin(angle));
                    var innerEnd=new Point(center.X+inner*Math.Cos(angle),center.Y+inner*Math.Sin(angle));
                    context.BeginFigure(outerStart,true,true);
                    context.ArcTo(outerEnd,new Size(outer,outer),0,fraction>.5,SweepDirection.Clockwise,true,false);
                    context.LineTo(innerEnd,true,false);
                    context.ArcTo(innerStart,new Size(inner,inner),0,fraction>.5,SweepDirection.Counterclockwise,true,false);
                }
            }
            geometry.Freeze();return geometry;
        }
        Geometry UsageArc(Point center,double inner,double outer,double fraction)
        {
            if(usageArc!=null && ActualWidth==arcWidth && ActualHeight==arcHeight && fraction==arcUsage)return usageArc;
            usageArc=AnnularSector(center,inner,outer,fraction);
            arcWidth=ActualWidth;arcHeight=ActualHeight;arcUsage=fraction;return usageArc;
        }
        Geometry Track(Point center,double inner,double outer)
        {
            if(trackGeometry==null || ActualWidth!=trackWidth || ActualHeight!=trackHeight) {
                trackGeometry=AnnularSector(center,inner,outer,1);
                trackWidth=ActualWidth;trackHeight=ActualHeight;
            }
            return trackGeometry;
        }

        void EnsureMask(double fraction,Rect image)
        {
            if(fireMask==null || maskUsage!=fraction) {
                int width=fire.Width,height=fire.Height,stride=checked(width*4);
                var pixels=new byte[checked(stride*height)];
                double nativeScale=ReferenceRadius/fire.BaseRadius;
                double total=fraction*Math.PI*2;
                // At very low usage keep a readable center in the short arc.
                double coreFade=Math.Min(CoreTaperRadians,total*.36);
                double plumeFade=Math.Min(PlumeTaperRadians,total*.48);
                for(int y=0;y<height;y++)for(int x=0;x<width;x++) {
                    double dx=x+.5-fire.CenterX,dy=y+.5-fire.CenterY;
                    double distance=Math.Sqrt(dx*dx+dy*dy)*nativeScale;
                    double angle=Math.Atan2(dx,-dy);if(angle<0)angle+=Math.PI*2;
                    double coverage=0;
                    if(fraction>0 && angle<total && distance>ClearCenter) {
                        double effect=1;
                        if(fraction<1) {
                            // Fade taller flames over more of the occupied arc,
                            // retaining full movie alpha away from the ends.
                            double fromEnd=total-angle;
                            double edge=Math.Min(angle,fromEnd);
                            double plume=Smooth(PlumeNearRadius,PlumeFarRadius,distance);
                            double fadeWidth=coreFade+plume*(plumeFade-coreFade);
                            // Recede through the upper part of a flame on a soft,
                            // curved edge. Its root keeps the meter's prior fade.
                            double plumeHeight=distance-PlumeNearRadius;
                            double side=angle<fromEnd?.6:2.5;
                            double curve=.50+.32*Math.Sin(plumeHeight*.24+side)+.18*Math.Sin(plumeHeight*.46-side);
                            double inset=plume*plumeFade*.25*curve;
                            effect=Smooth(0,fadeWidth,edge-inset);
                        }
                        coverage=Smooth(ClearCenter,CenterFeatherOuter,distance)*effect;
                    }
                    byte alpha=(byte)Math.Round(255*Math.Max(0,Math.Min(1,coverage)));
                    int i=y*stride+x*4;
                    pixels[i]=pixels[i+1]=pixels[i+2]=pixels[i+3]=alpha;
                }
                var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Pbgra32,null,pixels,stride);
                bitmap.Freeze();fireMask=bitmap;maskUsage=fraction;fireMaskBrush=null;FireMaskBuildCount++;
            }
            if(fireMaskBrush==null || maskBounds!=image) {
                var brush=new ImageBrush(fireMask) {
                    ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(0,0,fire.Width,fire.Height),
                    ViewportUnits=BrushMappingMode.Absolute,Viewport=image,Stretch=Stretch.Fill,
                    AlignmentX=AlignmentX.Left,AlignmentY=AlignmentY.Top,TileMode=TileMode.None
                };
                brush.Freeze();fireMaskBrush=brush;maskBounds=image;
            }
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double side=Math.Min(ActualWidth,ActualHeight);if(side<=0)return;
            var center=new Point(ActualWidth/2,ActualHeight/2);
            double inner=BandInnerRadiusDips,outer=BandOuterRadiusDips;
            bool contrast=HaloTheme.HighContrast;
            double trackHalf=side*TrackThickness/(2*ReferenceSide);
            double radius=(inner+outer)/2;
            double trackInner=contrast?inner:radius-trackHalf;
            double trackOuter=contrast?outer:radius+trackHalf;
            dc.DrawGeometry(contrast?SystemColors.GrayTextBrush:trackBrush,null,Track(center,trackInner,trackOuter));
            double fraction=Fraction(Usage);if(fraction<=0)return;
            Geometry sector=UsageArc(center,inner,outer,fraction);
            if(fire==null || contrast) {
                // Keep the real occupancy functional while loading/failed, or in
                // high contrast. A solid fill is never painted over the texture.
                Brush fallback=TryFindResource("Halo.Accent") as Brush??Brushes.Crimson;
                dc.DrawGeometry(fallback,null,sector);return;
            }
            Rect image=FireBounds;EnsureMask(fraction,image);
            // The bitmap bounds and source alpha contain the plumes. The angular
            // mask still guards the unoccupied part of the meter.
            dc.PushOpacityMask(fireMaskBrush);
            fire.Draw(dc,image,(double)GetValue(PhaseProperty));
            dc.Pop();
        }
    }

    internal sealed partial class Studio
    {
        static readonly DependencyProperty HomeMotionWiredProperty = DependencyProperty.RegisterAttached("HomeMotionWired",typeof(bool),typeof(Studio),new PropertyMetadata(false));
        static readonly DependencyProperty HomeMenuWiredProperty = DependencyProperty.RegisterAttached("HomeMenuWired",typeof(bool),typeof(Studio),new PropertyMetadata(false));
        static readonly DependencyProperty HomeRowOffsetProperty = DependencyProperty.RegisterAttached("HomeRowOffset",typeof(double),typeof(Studio),new PropertyMetadata(0d,delegate(DependencyObject sender,DependencyPropertyChangedEventArgs args) {
            var scroll=sender as ScrollViewer;if(scroll!=null)scroll.ScrollToHorizontalOffset((double)args.NewValue);
        }));
        HaloStorageRing homeStorageRing;
        HaloReaper homeReaper, homeSideReaper;
        bool homeMotionReady;
        bool homeTitleMotionActive;

        bool HomeDecorationActive { get { return !closed && C<Grid>("HomePage").IsVisible && Window.WindowState != WindowState.Minimized && !HaloTheme.ReducedMotion && SystemParameters.PowerLineStatus != PowerLineStatus.Offline; } }

        void InitHaloHomeMotion()
        {
            if (homeMotionReady) return;
            homeMotionReady = true;
            homeStorageRing = new HaloStorageRing();
            C<ContentControl>("HomeStorageVisual").Content = homeStorageRing;
            homeReaper = new HaloReaper { Width=180, Height=192, Focusable=true, IdleEnabled=true, OccasionalGlitchEnabled=true };
            AutomationProperties.SetName(homeReaper,"REAPER · animação do mascote");
            C<ContentControl>("HomeReaperArt").Content=homeReaper;
            homeSideReaper=new HaloReaper { Width=38, Height=42, Focusable=false, AutoGlitchOnEntrance=false, IdleEnabled=true, OccasionalGlitchEnabled=false };
            C<ContentControl>("HomeSidebarReaper").Content=homeSideReaper;
            C<TextBlock>("HomeHeroBrand").RenderTransform=new TranslateTransform();
            C<FrameworkElement>("HomeHeroBrandRed").RenderTransform=new TranslateTransform(1.7,0);
            C<FrameworkElement>("HomeHeroBrandCyan").RenderTransform=new TranslateTransform(-1.5,0);
            C<TextBlock>("HomeHeroBrand").SizeChanged+=delegate { FitHomeTitleEchoes(); };
            B("HomeAssistant").MouseEnter += delegate { homeSideReaper.TryGlitch(); };
            B("HomeAssistant").GotKeyboardFocus += delegate { homeSideReaper.TryGlitch(); };
            B("HomeStart").Click += delegate { C<ScrollViewer>("MainHomeScroll").ScrollToTop(); };
            B("HomePresets").Click += delegate { ShowHomePresets(B("HomePresets")); };
            B("HomeUsePreset").Click += delegate { ShowHomePresets(B("HomeUsePreset")); };
            B("HomeMore").Click += delegate { ShowHomeMore(); };
            var row=C<ScrollViewer>("HomeRecentScroll");
            row.PreviewMouseWheel+=(sender,args)=> {
                if(row.ScrollableWidth<=0 || (Keyboard.Modifiers&ModifierKeys.Control)!=0) return;
                ScrollHomeRow(row, row.HorizontalOffset+(args.Delta<0?230:-230)); args.Handled=true;
            };
            row.PreviewKeyDown+=(sender,args)=> {
                if(args.Key!=Key.Left&&args.Key!=Key.Right)return;
                ScrollHomeRow(row,row.HorizontalOffset+(args.Key==Key.Right?230:-230));args.Handled=true;
            };
            var page=C<Grid>("HomePage");
            page.IsVisibleChanged += delegate { RefreshHomeDecoration(); };
            page.SizeChanged += delegate { FitApprovedHome(); };
            Window.StateChanged += delegate { RefreshHomeDecoration(); };
            HaloTheme.Changed += HomeThemeMotionChanged;
            Window.Closed += delegate { HaloTheme.Changed -= HomeThemeMotionChanged; StopHomeDecoration(); };
            page.Loaded += delegate { FitApprovedHome(); WireHomeButtons(page); RefreshHomeDecoration(); };
        }

        void HomeThemeMotionChanged(object sender, EventArgs args) { RefreshHomeDecoration(); }
        void RefreshHomeStorageVisual(double ratio)
        {
            if(homeStorageRing==null) return;
            homeStorageRing.SetUsage(ratio); homeStorageRing.SetMotion(HomeDecorationActive);
        }
        void StopHomeDecoration()
        {
            homeTitleMotionActive=false;
            if(homeStorageRing!=null) homeStorageRing.SetMotion(false);
            if(homeReaper!=null) homeReaper.StopMotion();
            if(homeSideReaper!=null) homeSideReaper.StopMotion();
            C<ScrollViewer>("HomeRecentScroll").BeginAnimation(HomeRowOffsetProperty,null);
            StopHomeTree(C<Grid>("HomePage"));
        }
        void RefreshHomeDecoration()
        {
            homeReaper.MotionEnabled=HomeDecorationActive;
            homeSideReaper.MotionEnabled=HomeDecorationActive;
            if(!HomeDecorationActive) { StopHomeDecoration(); return; }
            homeStorageRing.SetMotion(true);
            homeReaper.TryGlitch();
            StartHomeTitleMotion();
            FadeHome(C<Border>("HomeHeroBorder"),.6,200);
            FadeHome(C<StackPanel>("HomeRecentMontages"),.6,240,80);
            FadeHome(C<StackPanel>("HomeSavedSection"),.6,240,150);
            FadeHome(C<StackPanel>("HomeExportSection"),.6,240,220);
            FadeHome(C<Border>("HomeStoragePanel"),.6,340,260);
        }
        void ScrollHomeRow(ScrollViewer scroll,double destination)
        {
            destination=Math.Max(0,Math.Min(scroll.ScrollableWidth,destination));
            if(!HomeDecorationActive){scroll.ScrollToHorizontalOffset(destination);return;}
            double start=scroll.HorizontalOffset;
            scroll.SetValue(HomeRowOffsetProperty,destination);
            scroll.BeginAnimation(HomeRowOffsetProperty,new DoubleAnimation(start,destination,TimeSpan.FromMilliseconds(220)){
                FillBehavior=FillBehavior.Stop,EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}
            },HandoffBehavior.SnapshotAndReplace);
        }
        void FitApprovedHome()
        {
            var page=C<Grid>("HomePage");
            bool compact=page.ActualWidth<1000;
            C<Border>("HomeRail").Width=compact?64:190;
            foreach(string id in new[]{"HomeStartLabel","HomeProjectsLabel","HomePresetsLabel","HomeDownloadLabel","HomeAssistantLabel"})
                C<FrameworkElement>(id).Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            var content=C<Grid>("HomeContent");
            bool stack=page.ActualWidth<1210;
            content.ColumnDefinitions[1].Width=new GridLength(stack?0:290);
            var storage=C<Border>("HomeStoragePanel");
            Grid.SetColumn(storage,stack?0:1); Grid.SetRow(storage,stack?1:0);
            storage.Width=stack?290:double.NaN;
            storage.HorizontalAlignment=stack?HorizontalAlignment.Left:HorizontalAlignment.Stretch;
            storage.Margin=stack?new Thickness(0,20,0,0):new Thickness(0);
            C<StackPanel>("HomeMainColumn").Margin=new Thickness(0,0,stack?0:22,0);
            content.Margin=compact?new Thickness(18,18,14,18):new Thickness(30,22,24,18);
            var hero=C<Grid>("HomeHeroGrid");
            bool tiny=page.ActualWidth<800;
            hero.ColumnDefinitions[1].Width=new GridLength(tiny?106:198);
            C<ContentControl>("HomeReaperArt").Width=tiny?96:180;
            C<ContentControl>("HomeReaperArt").Height=tiny?106:192;
            homeReaper.Width=tiny?96:180; homeReaper.Height=tiny?106:192;
            C<TextBlock>("HomeHeroBrand").FontSize=tiny?31:45;
            C<TextBlock>("HomeHeroSlogan").FontSize=tiny?13:17;
            FitHomeTitleEchoes();
            FitHomeRecents();
        }
        void FitHomeTitleEchoes()
        {
            var title=C<TextBlock>("HomeHeroBrand");
            double w=title.ActualWidth,h=title.ActualHeight;
            C<FrameworkElement>("HomeHeroBrandRed").Clip=new RectangleGeometry(new Rect(0,h*.30,w,h*.24));
            C<FrameworkElement>("HomeHeroBrandCyan").Clip=new RectangleGeometry(new Rect(0,h*.60,w,h*.18));
        }
        // Brief, low-opacity chromatic echoes; the readable title never flashes off.
        // WPF holds the resting value between bursts, with no timer or per-frame code.
        static DoubleAnimationUsingKeyFrames HomeTitleBurst(double first,double second,double third)
        {
            var motion=new DoubleAnimationUsingKeyFrames {
                Duration=TimeSpan.FromSeconds(14),BeginTime=TimeSpan.FromMilliseconds(650),
                RepeatBehavior=RepeatBehavior.Forever,FillBehavior=FillBehavior.Stop
            };
            motion.KeyFrames.Add(new DiscreteDoubleKeyFrame(0,KeyTime.FromTimeSpan(TimeSpan.Zero)));
            motion.KeyFrames.Add(new DiscreteDoubleKeyFrame(first,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(80))));
            motion.KeyFrames.Add(new DiscreteDoubleKeyFrame(second,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(125))));
            motion.KeyFrames.Add(new DiscreteDoubleKeyFrame(third,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(170))));
            motion.KeyFrames.Add(new DiscreteDoubleKeyFrame(first*.65,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(230))));
            motion.KeyFrames.Add(new LinearDoubleKeyFrame(0,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(300))));
            motion.KeyFrames.Add(new DiscreteDoubleKeyFrame(0,KeyTime.FromTimeSpan(TimeSpan.FromSeconds(14))));
            return motion;
        }
        void StartHomeTitleMotion()
        {
            var title=C<TextBlock>("HomeHeroBrand");
            var red=C<FrameworkElement>("HomeHeroBrandRed");var cyan=C<FrameworkElement>("HomeHeroBrandCyan");
            title.RenderTransform.BeginAnimation(TranslateTransform.XProperty,null);
            red.BeginAnimation(UIElement.OpacityProperty,null);cyan.BeginAnimation(UIElement.OpacityProperty,null);
            homeTitleMotionActive=HomeDecorationActive && !HaloTheme.HighContrast;
            if(!homeTitleMotionActive) return;
            title.RenderTransform.BeginAnimation(TranslateTransform.XProperty,HomeTitleBurst(.8,-.9,.4),HandoffBehavior.SnapshotAndReplace);
            red.BeginAnimation(UIElement.OpacityProperty,HomeTitleBurst(.30,.18,.24),HandoffBehavior.SnapshotAndReplace);
            cyan.BeginAnimation(UIElement.OpacityProperty,HomeTitleBurst(.24,.14,.20),HandoffBehavior.SnapshotAndReplace);
        }
        static void HomeAnimate(Animatable target,DependencyProperty property,double goal,int ms)
        {
            double from=(double)target.GetValue(property);
            target.SetValue(property,goal);
            target.BeginAnimation(property,new DoubleAnimation(from,goal,TimeSpan.FromMilliseconds(ms)){FillBehavior=FillBehavior.Stop},HandoffBehavior.SnapshotAndReplace);
        }
        static void StopHomeTree(DependencyObject node)
        {
            var element=node as UIElement;
            if(element!=null)
            {
                element.BeginAnimation(UIElement.OpacityProperty,null);
                var scale=element.RenderTransform as ScaleTransform;
                if(scale!=null) {scale.BeginAnimation(ScaleTransform.ScaleXProperty,null);scale.BeginAnimation(ScaleTransform.ScaleYProperty,null);}
                var shift=element.RenderTransform as TranslateTransform;
                if(shift!=null) {shift.BeginAnimation(TranslateTransform.XProperty,null);shift.BeginAnimation(TranslateTransform.YProperty,null);}
            }
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++) StopHomeTree(VisualTreeHelper.GetChild(node,i));
        }
        void FadeHome(UIElement target,double from,int ms,int delay=0)
        {
            if(!HomeDecorationActive || !target.IsVisible) return;
            target.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(from,1,TimeSpan.FromMilliseconds(ms)){FillBehavior=FillBehavior.Stop,BeginTime=TimeSpan.FromMilliseconds(delay)},HandoffBehavior.SnapshotAndReplace);
        }

        void WireHomeButtons(DependencyObject node)
        {
            var button=node as Button;
            if(button!=null) HookHomeButtonMotion(button);
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++) WireHomeButtons(VisualTreeHelper.GetChild(node,i));
        }
        void HookHomeButtonMotion(Button button)
        {
            if((bool)button.GetValue(HomeMotionWiredProperty)) return;
            button.SetValue(HomeMotionWiredProperty,true);
            button.PreviewMouseLeftButtonDown+=delegate { HomeButtonPress(button); };
            button.PreviewKeyDown+=(s,e)=> { if(!e.IsRepeat&&(e.Key==Key.Space||e.Key==Key.Enter)) HomeButtonPress(button); };
            button.MouseEnter+=delegate { FadeHome(button,.80,160); };
            button.GotKeyboardFocus+=delegate { FadeHome(button,.80,160); };
        }
        void HomeButtonPress(Button button)
        {
            if(!HomeDecorationActive) return;
            button.ApplyTemplate();
            var box=button.Template==null?null:button.Template.FindName("Box",button) as FrameworkElement;
            if(box==null || box.RenderTransform!=Transform.Identity) return;
            var scale=new ScaleTransform(1,1); box.RenderTransformOrigin=new Point(.5,.5); box.RenderTransform=scale;
            var press=new DoubleAnimation(1,.975,TimeSpan.FromMilliseconds(85)){AutoReverse=true,FillBehavior=FillBehavior.Stop};
            press.Completed+=delegate { scale.BeginAnimation(ScaleTransform.ScaleXProperty,null);scale.BeginAnimation(ScaleTransform.ScaleYProperty,null);box.ClearValue(UIElement.RenderTransformProperty); };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,press);scale.BeginAnimation(ScaleTransform.ScaleYProperty,press);

        }

        void HookHomeCardMotion(Button button,Image thumbnail,Border resume,Border border)
        {
            HookHomeButtonMotion(button);
            resume.Name="HomeResumeOverlay";
            AutomationProperties.SetName(resume,"Retomar");
            var shift=new TranslateTransform(0,4); resume.RenderTransform=shift;
            var zoom=new ScaleTransform(1,1); thumbnail.RenderTransformOrigin=new Point(.5,.5);thumbnail.RenderTransform=zoom;
            Action refresh=delegate {
                bool on=button.IsMouseOver||button.IsKeyboardFocusWithin;
                border.SetResourceReference(Border.BorderBrushProperty,on?"Halo.Accent":"Edge");
                double goal=on?1:0;
                if(!HomeDecorationActive) { resume.BeginAnimation(UIElement.OpacityProperty,null);resume.Opacity=goal;shift.Y=0;zoom.ScaleX=zoom.ScaleY=1;return; }
                double prior=resume.Opacity;resume.Opacity=goal;
                resume.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(prior,goal,TimeSpan.FromMilliseconds(150)){FillBehavior=FillBehavior.Stop},HandoffBehavior.SnapshotAndReplace);
                HomeAnimate(shift,TranslateTransform.YProperty,on?0:4,170);
                HomeAnimate(zoom,ScaleTransform.ScaleXProperty,on?1.025:1,180);
                HomeAnimate(zoom,ScaleTransform.ScaleYProperty,on?1.025:1,180);
            };
            button.MouseEnter+=delegate{refresh();};button.MouseLeave+=delegate{refresh();};
            button.GotKeyboardFocus+=delegate{refresh();};button.LostKeyboardFocus+=delegate{refresh();};
            button.IsVisibleChanged+=(s,e)=> {if(!(bool)e.NewValue) {resume.BeginAnimation(UIElement.OpacityProperty,null);shift.BeginAnimation(TranslateTransform.YProperty,null);zoom.BeginAnimation(ScaleTransform.ScaleXProperty,null);zoom.BeginAnimation(ScaleTransform.ScaleYProperty,null);}};
        }

        void PrepareHomeMenu(ContextMenu menu)
        {
            if(darkEditorMenuItemStyle==null) darkEditorMenuItemStyle=LayerMenuStyle();
            // Separators are independent controls, not MenuItem containers.
            menu.Resources[typeof(MenuItem)]=darkEditorMenuItemStyle;
            foreach(object entry in menu.Items)
            {
                var item=entry as MenuItem;
                if(item!=null) item.Style=darkEditorMenuItemStyle;
            }
            if((bool)menu.GetValue(HomeMenuWiredProperty)) return;
            menu.SetValue(HomeMenuWiredProperty,true);
            menu.AddHandler(Keyboard.KeyDownEvent,new KeyEventHandler(delegate(object sender,KeyEventArgs args) {
                if(args.Key!=Key.Escape) return;
                menu.IsOpen=false;args.Handled=true;
            }),true);
            menu.Closed+=delegate {
                var trigger=menu.PlacementTarget as Button;
                // Let WPF finish leaving menu mode before restoring keyboard focus.
                Window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,new Action(delegate {
                    if(!closed&&trigger!=null&&trigger.IsVisible&&trigger.IsEnabled) trigger.Focus();
                }));
                menu.BeginAnimation(UIElement.OpacityProperty,null);
            };
            menu.Opened+=delegate { if(HomeDecorationActive) menu.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.5,1,TimeSpan.FromMilliseconds(160)){FillBehavior=FillBehavior.Stop}); };
        }
        void OpenHomeMenu(Button owner,ContextMenu menu)
        {
            PrepareHomeMenu(menu);
            menu.PlacementTarget=owner;menu.Placement=PlacementMode.Bottom;
            owner.ContextMenu=menu;menu.IsOpen=true;
        }
        void ShowHomePresets(Button owner)
        {
            var menu=CreateDarkEditorMenu();
            var open=new MenuItem{Header="Gerenciar meus presets de edição"};
            open.Click+=delegate { Navigate(StudioPage.Editor); C<TabItem>("PresetsTab").IsSelected=true; C<TabItem>("PresetsTab").Focus(); };
            menu.Items.Add(open);
            OpenHomeMenu(owner,menu);
        }
        void ShowHomeMore()
        {
            var menu=CreateDarkEditorMenu();
            Action<string,string> add=(caption,id)=> {var item=new MenuItem{Header=caption};item.Click+=delegate{B(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));};menu.Items.Add(item);};
            add("Corte rápido · vídeo de 10 segundos","HomeEdit");add("Importar vídeo","HomeOpen");add("Biblioteca musical","HomeMusic");
            OpenHomeMenu(B("HomeMore"),menu);
        }
    }
}
