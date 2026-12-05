using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Amk
{
    // A dedicated row keeps the instructions clear of the control the user is learning.
    internal sealed class ContextTutorial
    {
        internal sealed class Step
        {
            internal readonly Func<FrameworkElement> Target;
            internal readonly Func<string> Text;
            internal Action OnEnter { get; set; }
            internal Step(Func<FrameworkElement> target, string text) : this(target, () => text) { }
            internal Step(Func<FrameworkElement> target, Func<string> text) { Target=target; Text=text; }
        }

        readonly ContentControl host;
        readonly Button launch;
        readonly Step[] steps;
        readonly TextBlock progress, caption;
        Window window;
        AdornerLayer layer;
        TargetMark mark;
        DispatcherOperation pending;
        int index=-1;
        bool changing;

        internal FrameworkElement CurrentTarget { get; private set; }
        internal Button Next { get; private set; }
        internal Button Back { get; private set; }
        internal Button Dismiss { get; private set; }
        internal bool IsOpen { get { return index>=0; } }
        internal bool IsLast { get; private set; }
        internal bool HasMarker { get { return mark!=null; } }
        internal string Caption { get { return caption.Text; } }
        internal string Progress { get { return progress.Text; } }

        internal ContextTutorial(ContentControl host, Button launch, params Step[] steps)
        {
            this.host=host; this.launch=launch; this.steps=steps;
            host.Visibility=Visibility.Collapsed;
            host.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            var panel=new StackPanel();
            caption=new TextBlock { TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,0,0,3) };
            AutomationProperties.SetAutomationId(caption,"ContextTutorialCaption");
            AutomationProperties.SetLiveSetting(caption,AutomationLiveSetting.Polite);
            panel.Children.Add(caption);
            var commands=new WrapPanel();
            panel.Children.Add(commands);
            progress=new TextBlock { FontSize=11, VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(0,0,7,0) };
            progress.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            commands.Children.Add(progress);
            Back=AddButton(commands,"Anterior","ContextTutorialBack",delegate { Move(-1); });
            Next=AddButton(commands,"Próximo","ContextTutorialNext",delegate { if (IsLast) Close(); else Move(1); });
            Dismiss=AddButton(commands,"Pular tutorial","ContextTutorialClose",Close);
            AutomationProperties.SetName(Dismiss,"Fechar tutorial");
            var card=new Border { Child=panel, Padding=new Thickness(7,5,4,4), BorderThickness=new Thickness(2,0,0,0) };
            card.SetResourceReference(Border.BackgroundProperty,"Surface");
            card.SetResourceReference(Border.BorderBrushProperty,"Muted");
            host.Content=card;
            launch.Click+=delegate { if (IsOpen) Close(); else Start(); };
            host.IsVisibleChanged+=delegate { if (IsOpen && !host.IsVisible) End(false); };
        }

        static Button AddButton(Panel panel,string label,string id,Action action)
        {
            var button=new Button { Content=label, Padding=new Thickness(5,2,5,2), Margin=new Thickness(0,0,4,0) };
            AutomationProperties.SetAutomationId(button,id);
            button.Click+=delegate { action(); };
            panel.Children.Add(button);
            return button;
        }

        internal void Start()
        {
            if (!launch.IsLoaded || !launch.IsVisible) return;
            End(false);
            window=Window.GetWindow(host);
            if (window!=null) window.PreviewKeyDown+=KeyPressed;
            host.Visibility=Visibility.Visible;
            Move(1);
            if (IsOpen) Next.Focus();
        }

        internal void StartWhenLoaded()
        {
            if (launch.IsLoaded) { Start(); return; }
            RoutedEventHandler loaded=null;
            loaded=delegate { launch.Loaded-=loaded; Start(); };
            launch.Loaded+=loaded;
        }

        void KeyPressed(object sender,KeyEventArgs e)
        {
            if (e.Key!=Key.Escape || !IsOpen) return;
            e.Handled=true;
            Close();
        }

        bool Available(int n)
        {
            if (steps[n].OnEnter!=null) return true;
            var target=steps[n].Target();
            return target!=null && target.IsVisible;
        }
        int Find(int start,int direction)
        {
            for (int n=start; n>=0 && n<steps.Length; n+=direction)
                if (Available(n)) return n;
            return -1;
        }

        void Move(int direction)
        {
            if (changing) return;
            if (!ShowFrom(index+direction,direction) && direction>0) Close();
        }

        bool ShowFrom(int start,int direction)
        {
            int previous=index;
            changing=true;
            try
            {
                for (int n=Find(start,direction);n>=0;n=Find(n+direction,direction))
                {
                    index=n;
                    if (steps[n].OnEnter!=null) steps[n].OnEnter();
                    if (!IsOpen) return false;
                    var target=steps[n].Target();
                    if (target!=null && target.IsVisible) break;
                    index=previous;
                }
            }
            finally { changing=false; }
            if (index==previous) return false;
            Refresh();
            return true;
        }

        internal void Refresh()
        {
            if (changing || !IsOpen) return;
            var target=steps[index].Target();
            if (target==null || !target.IsVisible)
            {
                if (!ShowFrom(index+1,1) && !ShowFrom(index-1,-1)) Close();
                return;
            }
            int count=0, number=0;
            for (int n=0;n<steps.Length;n++) if (Available(n)) { count++; if(n==index) number=count; }
            progress.Text=number+" de "+count;
            caption.Text=steps[index].Text();
            AutomationProperties.SetName(host,"Tutorial, "+progress.Text+". "+caption.Text);
            Back.IsEnabled=number>1;
            IsLast=number==count;
            Next.Content=IsLast ? "Concluir" : "Próximo";
            if (target==CurrentTarget && mark!=null) return;
            RemoveMark();
            CurrentTarget=target;
            if (pending!=null) pending.Abort();
            pending=host.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
                pending=null;
                if (!IsOpen || CurrentTarget!=target || !target.IsVisible) return;
                // Keep the top edge and its arrow inside short scrolling panels,
                // even when a multiline text box is taller than the viewport.
                target.BringIntoView(new Rect(0,0,target.ActualWidth,Math.Min(24,target.ActualHeight)));
                target.UpdateLayout();
                if (!IsOpen || CurrentTarget!=target) return;
                layer=AdornerLayer.GetAdornerLayer(target);
                if (layer!=null) { mark=new TargetMark(target); layer.Add(mark); }
            }));
        }

        internal void Close() { End(true); }
        void End(bool restore)
        {
            if (pending!=null) { pending.Abort(); pending=null; }
            if (window!=null) { window.PreviewKeyDown-=KeyPressed; window=null; }
            RemoveMark();
            CurrentTarget=null;
            index=-1;
            IsLast=false;
            host.Visibility=Visibility.Collapsed;
            if (restore && launch.IsVisible) launch.Focus();
        }
        void RemoveMark()
        {
            if (layer!=null && mark!=null) layer.Remove(mark);
            layer=null; mark=null;
        }

        sealed class TargetMark : Adorner
        {
            internal TargetMark(UIElement target) : base(target)
            {
                IsHitTestVisible=false; Focusable=false; IsClipEnabled=true;
                AutomationProperties.SetAutomationId(this,"ContextTutorialArrow");
            }
            protected override void OnRender(DrawingContext dc)
            {
                var size=AdornedElement.RenderSize;
                if (size.Width<4 || size.Height<4) return;
                double x=size.Width-2, y=2;
                double length=Math.Min(12,Math.Min(size.Width,size.Height)*.43);
                Point tail=new Point(x,y), tip=new Point(x-length,y+length*.64);
                var arrow=new StreamGeometry();
                using(var draw=arrow.Open())
                {
                    draw.BeginFigure(tail,false,false); draw.LineTo(tip,true,false);
                    draw.BeginFigure(new Point(tip.X+length*.26,tip.Y-length*.62),false,false);
                    draw.LineTo(tip,true,false); draw.LineTo(new Point(tip.X+length*.66,tip.Y+length*.10),true,false);
                }
                arrow.Freeze();
                var border=new Rect(1.5,1.5,size.Width-3,size.Height-3);
                var ink=SystemParameters.HighContrast ? SystemColors.HighlightBrush : Brushes.LightPink;
                var edge=new Pen(SystemParameters.HighContrast ? SystemColors.WindowBrush : Brushes.Black,3);
                var line=new Pen(ink,1.5);
                dc.DrawRoundedRectangle(null,edge,border,3,3);
                dc.DrawRoundedRectangle(null,line,border,3,3);
                dc.DrawGeometry(null,edge,arrow);
                dc.DrawGeometry(null,line,arrow);
            }
        }
    }
}
