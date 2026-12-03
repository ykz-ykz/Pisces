using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Pisces
{
    internal sealed class FamilyAtlasScene : Canvas, IDisposable
    {
        sealed class Actor
        {
            internal FamilyAtlas.Item Item;
            internal Button Button;
            internal Grid Head;
            internal TextBlock Title,Meaning;
            internal WordSurface.Highlight Glow;
            internal bool Lit;
            internal MatrixTransform Transform=new MatrixTransform();
            internal BlurEffect Blur;
            internal Vector P,V,Target,Correction;
            internal double Z,Zv,Depth,K,Kv,Scale,A,Av,Reveal,Reflow;
            internal bool Exiting;
            internal Size Size;
            internal Rect Box,LayoutBox;
            internal double Parallax;
            internal Point Screen,TitleCenter;
            internal bool Arranged;
        }
        sealed class Wire
        {
            internal Actor From,To;
            internal double A,V,Target,Reveal;
        }
        struct Pose
        {
            internal double X,Y,Z,K;
            internal Pose(double x,double y,double z,double k){X=x;Y=y;Z=z;K=k;}
        }
        struct Gap {internal double Start,End;}
        sealed class Bookmark
        {
            internal int Page;
            internal bool Basis;
            internal FamilyAtlas.Context Context;
        }
        sealed class WireLayer : FrameworkElement
        {
            readonly FamilyAtlasScene scene;
            internal WireLayer(FamilyAtlasScene scene){this.scene=scene;IsHitTestVisible=false;}
            protected override void OnRender(DrawingContext dc){scene.DrawWires(dc);}
        }
        readonly Task<FamilyAtlas> source;
        readonly Brush ink,muted;
        readonly Pen wirePen;
        readonly WireLayer lines;
        readonly ControlTemplate template;
        readonly bool motion;
        readonly List<Actor> actors=new List<Actor>(18);
        readonly Dictionary<string,Actor> byId=new Dictionary<string,Actor>();
        readonly Dictionary<string,Wire> wires=new Dictionary<string,Wire>();
        readonly List<string> expired=new List<string>();
        readonly List<Actor> drawn=new List<Actor>(18);
        Gap[] gaps=new Gap[24];
        readonly SemaphoreSlim worker=new SemaphoreSlim(1,1);
        readonly Dictionary<string,Bookmark> bookmarks=new Dictionary<string,Bookmark>();
        readonly DispatcherTimer centerHover=new DispatcherTimer(DispatcherPriority.Input);
        Actor dwelling,pressedWord;
        Point wordDown;
        long hoverSince;
        readonly Stopwatch clock=Stopwatch.StartNew();
        CancellationTokenSource operation;
        FamilyAtlas model;
        FamilyAtlas.Term focus;
        FamilyAtlas.Context context=new FamilyAtlas.Context();
        Dictionary<string,Vector> look=new Dictionary<string,Vector>();
        internal FamilyAtlas.View View {get;private set;}
        internal event Action Changed;
        internal event Action<string> WordRequested;
        internal string Error {get;private set;}
        bool basis,wide,disposed,rendering,narrow,orbiting,layoutPending;
        int page;
        Vector pan,panV,pointer,pointerV,pointerGoal,orbit,orbitGoal,grabOrbit;
        Point grab,pointerEntry;
        Vector entryOffset;
        bool trackingPointer;
        const double ParallaxX=3.8,ParallaxY=2.8,MaxDepth=1.3;
        double previous;
        TimeSpan lastPresentation;
        internal FamilyAtlasScene(Task<FamilyAtlas> source,Brush ink,Brush muted,ControlTemplate template,bool motion)
        {
            this.source=source;this.ink=ink;this.muted=muted;this.template=template;this.motion=motion;
            TextOptions.SetTextHintingMode(this,TextHintingMode.Animated);
            // Words here scale and move continuously; pixel-snapped Display layout would shimmer.
            TextOptions.SetTextFormattingMode(this,TextFormattingMode.Ideal);
            ClipToBounds=true;Background=Brushes.Transparent;wirePen=new Pen(muted,1.05){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
            lines=new WireLayer(this);Children.Add(lines);
            Loaded+=delegate{if(View==null && operation==null)Request(null);};
            SizeChanged+=delegate{
                if(disposed || ActualWidth<1 || ActualHeight<1)return;
                lines.Width=ActualWidth;lines.Height=ActualHeight;
                bool small=ActualWidth<335;
                if(small!=narrow){narrow=small;if(IsLoaded){Request(null);return;}}
                if(View!=null)Apply(View,null,IsVisible&&motion);
            };
            IsVisibleChanged+=delegate{if(!IsVisible){Stop();ResetDwell(true);foreach(var a in actors)Light(a,false,true);trackingPointer=false;}else if(View!=null)Wake();};
            centerHover.Tick+=delegate {
                centerHover.Stop();
                if(dwelling==null || !IsVisible || !dwelling.Head.IsMouseOver || orbiting || Mouse.Captured!=null || Mouse.LeftButton==MouseButtonState.Pressed){ResetDwell();return;}
                if(Armed(dwelling)){Light(dwelling,true);return;}
                double ms=(Stopwatch.GetTimestamp()-hoverSince)*1000d/Stopwatch.Frequency;
                centerHover.Interval=TimeSpan.FromMilliseconds(Math.Max(1,Math.Ceiling(WordSurface.HoverMilliseconds-ms)));centerHover.Start();
            };
            MouseMove+=PointerMove;
            MouseLeave+=delegate{
                if(!motion||!IsVisible)return;
                var p=DesktopPointer();
                if(p.X>=0&&p.X<ActualWidth&&p.Y>=0&&p.Y<ActualHeight)return;
                LeavePointer();
            };
            MouseLeftButtonDown+=delegate(object s,MouseButtonEventArgs e){
                if(e.Handled || e.OriginalSource!=this)return;
                BeginOrbit(e);
            };
            MouseLeftButtonUp+=delegate(object s,MouseButtonEventArgs e){
                if(!orbiting)return;
                ReleaseMouseCapture();e.Handled=true;
                Actor center;if(focus!=null&&byId.TryGetValue(focus.Key,out center))Hover(center);
            };
            LostMouseCapture+=delegate{if(orbiting){orbiting=false;trackingPointer=false;}};
        }
        public void Dispose()
        {
            disposed=true;if(operation!=null)operation.Cancel();Stop();
            ResetDwell();Children.Clear();actors.Clear();byId.Clear();wires.Clear();Changed=null;WordRequested=null;
        }
        internal bool IsAnimating {get{return rendering;}}
        internal void ToggleZoom(){Zoom(!wide);}
        internal void Zoom(bool value){if(focus==null || wide==value)return;wide=value;Request(null);}
        internal void NextPage(){
            if(View==null||View.Pages<2||focus.Key!=View.Items[0].Term.Key)return;
            page=(page+1)%View.Pages;
            bookmarks[focus.Key]=new Bookmark{Page=page,Basis=basis,Context=context};
            Request(null);
        }
        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);if(e.Delta==0)return;
            Zoom(e.Delta<0);e.Handled=true;
        }
        Point DesktopPointer()
        {
            var p=System.Windows.Forms.Cursor.Position;
            return PresentationSource.FromVisual(this)==null ? new Point(-1,-1) : PointFromScreen(new Point(p.X,p.Y));
        }
        void SetPointerGoal(Vector value)
        {
            if((pointerGoal-value).LengthSquared<.000001)return;
            pointerGoal=value;Wake();
        }
        void LeavePointer(){trackingPointer=false;SetPointerGoal(new Vector());}
        void TrackParallax(Point p)
        {
            if(p.X<0||p.X>ActualWidth||p.Y<0||p.Y>ActualHeight){LeavePointer();return;}
            if(!trackingPointer){trackingPointer=true;pointerEntry=p;entryOffset=pointer;}
            var delta=p-pointerEntry;
            SetPointerGoal(new Vector(Clamp(entryOffset.X+2*delta.X/ActualWidth,-1,1),Clamp(entryOffset.Y+2*delta.Y/ActualHeight,-1,1)));
        }
        void BeginOrbit(MouseButtonEventArgs e)
        {
            ResetDwell();grab=e.GetPosition(this);grabOrbit=orbitGoal;orbiting=CaptureMouse();e.Handled=true;
        }
        void PointerMove(object sender,MouseEventArgs e)
        {
            if(ActualWidth<1||ActualHeight<1)return;
            // A transforming WPF child can re-hit-test beneath a stationary cursor.
            // Drive parallax from the desktop point and ignore duplicate target positions.
            var p=e.StylusDevice==null?DesktopPointer():e.GetPosition(this);
            if(pressedWord!=null && (Math.Abs(p.X-wordDown.X)>=SystemParameters.MinimumHorizontalDragDistance||
                Math.Abs(p.Y-wordDown.Y)>=SystemParameters.MinimumVerticalDragDistance))pressedWord=null;
            if(orbiting){
                var d=p-grab;var goal=new Vector(Clamp(grabOrbit.X+d.X*.005,-.27,.27),Clamp(grabOrbit.Y-d.Y*.004,-.20,.20));
                if(goal!=orbitGoal){orbitGoal=goal;layoutPending=true;Wake();}
            }else if(motion && e.StylusDevice==null)TrackParallax(p);
        }
        void Choose(Actor a)
        {
            if(disposed||a.Exiting||View==null||a.Item.Term.Key==View.Items[0].Term.Key)return;
            var item=a.Item;string id=item.Term.Key,old=View.Items[0].Term.Key;
            var children=View.Items.Where(n=>n.Parent==id).Select(n=>n.Term.Key).ToArray();
            context=new FamilyAtlas.Context{
                Preferred=new[]{item.Edge.Via,item.Parent}.Concat(children).Concat(View.Items.Select(n=>n.Term.Key)).Where(k=>k!=null && k!=id).Distinct().ToArray(),
                Seen=new[]{old}.Concat(children).Concat(View.Items.Select(n=>n.Term.Key)).Distinct().ToArray(),
                Junction=item.Level==1 && children.Length==2
            };
            look=actors.Where(n=>!n.Exiting).ToDictionary(n=>n.Item.Term.Key,n=>new Vector(
                (n.P.X-a.P.X)/Math.Max(1,SpanX),(n.P.Y-a.P.Y)/Math.Max(1,SpanY)));
            focus=item.Term;basis=item.Edge.Role=="词基";wide=false;page=0;
            Bookmark saved;
            if(bookmarks.TryGetValue(id,out saved)){page=saved.Page;basis=saved.Basis;context=saved.Context;}
            Request(id);
        }
        async void Request(string selected)
        {
            if(disposed)return;
            if(operation!=null)operation.Cancel();
            var op=new CancellationTokenSource();operation=op;
            var token=op.Token;var term=focus;var preferred=context;
            bool asBase=basis,overview=wide,small=narrow;int requested=page;
            try{
                var graph=await source;
                token.ThrowIfCancellationRequested();model=graph;
                await worker.WaitAsync(token);
                FamilyAtlas.View next;
                try{next=await Task.Run(()=>graph.Build(term??graph.Start,asBase,overview,requested,small,preferred,token),token);}
                finally{worker.Release();}
                if(disposed||operation!=op)return;
                focus=next.Items[0].Term;page=next.Page;Error=null;
                Apply(next,selected,View!=null && IsVisible && motion);
                if(Changed!=null)Changed();
            }catch(OperationCanceledException){}
            catch(Exception e){if(!disposed&&operation==op){Error=e.Message;if(Changed!=null)Changed();}}
            finally{if(operation==op)operation=null;op.Dispose();}
        }
        double SpanX{get{return Math.Min(ActualWidth*.5,208);}}
        double SpanY{get{return ActualHeight*.5;}}
        static double Clamp(double n,double lo,double hi){return Math.Max(lo,Math.Min(hi,n));}
        double Cost(string id,double x,double y)
        {
            Vector previous;return look.TryGetValue(id,out previous)?(previous-new Vector(x,y)).LengthSquared:0;
        }
        static readonly double[][] Rings={
            new double[0],new[]{0d,-.50},new[]{-.2,-.48,.2,.48},
            new[]{-.3,-.55,.55,.15,-.35,.59},new[]{-.37,-.48,.38,.48,.48,-.32,-.48,.33},
            new[]{-.32,-.64,.29,.63,.56,-.28,.60,.24,-.64,.12},
            new[]{-.36,-.63,.36,.63,.48,-.48,.62,.07,-.48,.49,-.62,-.07},
            new[]{-.32,-.72,.32,.72,.43,-.60,.66,-.14,.63,.36,-.42,.6,-.63,-.03},
            new[]{-.32,-.74,.32,.74,.43,-.64,.66,-.23,.64,.29,-.43,.64,-.66,.21,-.64,-.30}};
        static readonly Point[] Pair={new Point(-.20,-.405),new Point(.20,.405)};
        static readonly Point[] Fork={new Point(.05,-.435),new Point(-.49,.22),new Point(.49,.22)};
        static readonly Point[] PairTips={new Point(-.55,-.745),new Point(.32,-.755),new Point(-.32,.755),new Point(.55,.745)};
        static readonly Point[] ForkTips={new Point(-.43,-.77),new Point(.44,-.78),new Point(-.69,.57),new Point(-.30,.83),new Point(.69,.57),new Point(.30,.83)};
        Dictionary<string,Pose> Positions(FamilyAtlas.View view)
        {
            var result=new Dictionary<string,Pose>();double best=Double.PositiveInfinity;
            bool fork=view.Branches==3;var hubs=fork?Fork:Pair;var tips=fork?ForkTips:PairTips;
            foreach(int sy in new[]{1,-1})foreach(int sx in new[]{1,-1}){
                var option=new Dictionary<string,Pose>();double score=0;
                foreach(var hub in view.Items.Where(n=>n.Level==1)){
                    int i=hub.Slot;Point p;
                    if(view.Wide){var ring=Rings[view.Branches];p=new Point(ring[2*i],ring[2*i+1]);}
                    else p=hubs[i];
                    double x=p.X*sx,y=p.Y*sy;
                    option.Add(hub.Term.Key,new Pose(x,y,view.Wide?-10+7*Math.Cos(i*1.7):(i==0?6:2),view.Wide?.96:1.04));
                    score+=1.6*Cost(hub.Term.Key,x,y);
                    var kids=view.Items.Where(n=>n.Parent==hub.Term.Key).OrderBy(n=>n.Slot).ToArray();
                    var places=kids.Select(n=>new Point((kids.Length==1?p.X:tips[n.Slot].X)*sx,tips[n.Slot].Y*sy)).ToArray();
                    if(kids.Length==2 && Cost(kids[0].Term.Key,places[1].X,places[1].Y)+Cost(kids[1].Term.Key,places[0].X,places[0].Y)<
                        Cost(kids[0].Term.Key,places[0].X,places[0].Y)+Cost(kids[1].Term.Key,places[1].X,places[1].Y))Array.Reverse(places);
                    for(int j=0;j<kids.Length;j++){var k=kids[j];var at=places[j];score+=Cost(k.Term.Key,at.X,at.Y);
                        option.Add(k.Term.Key,new Pose(at.X,at.Y,j==0?-16:-7,.94));}
                }
                if(score<best){result=option;best=score;}
            }
            result.Add(view.Items[0].Term.Key,new Pose(0,0,view.Wide?0:17,view.Wide?1.19:1.44));return result;
        }
        Actor Make(FamilyAtlas.Item item)
        {
            var stack=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center};
            var title=new TextBlock{Text=item.Term.Text,Foreground=ink,FontWeight=FontWeights.SemiBold,FontSize=18,HorizontalAlignment=HorizontalAlignment.Center,TextAlignment=TextAlignment.Center,
                TextWrapping=TextWrapping.Wrap,MaxHeight=48,TextTrimming=TextTrimming.CharacterEllipsis};
            var gloss=new TextBlock{Foreground=muted,FontSize=12.5,TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis,
                MaxHeight=42,TextAlignment=TextAlignment.Center,Margin=new Thickness(0,2,0,0)};
            var head=new Grid{Background=Brushes.Transparent,HorizontalAlignment=HorizontalAlignment.Center};head.Children.Add(title);stack.Children.Add(head);stack.Children.Add(gloss);
            var a=new Actor{Item=item,Head=head,Title=title,Meaning=gloss};
            a.Button=new Button{Content=stack,Template=template,Foreground=ink,Padding=new Thickness(3,2,3,2),Cursor=item.Level==0 ? null : Cursors.Hand,
                MinHeight=36,RenderTransform=a.Transform,Opacity=0};
            a.Button.Click+=delegate{
                if(a.Exiting||disposed)return;
                if(a.Item.Level!=0){Choose(a);return;}
                var open=WordRequested;if(open!=null)open(a.Item.Term.Text);
            };
            a.Button.PreviewMouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e){
                if(a.Item.Level!=0)return;
                if(!Armed(a)||!a.Head.IsMouseOver){BeginOrbit(e);return;}
                pressedWord=a;wordDown=e.GetPosition(this);
            };
            a.Button.PreviewMouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e){
                if(a.Item.Level!=0||!a.Button.IsMouseCaptured)return;
                bool accept=pressedWord==a&&new Rect(a.Title.RenderSize).Contains(e.GetPosition(a.Title));
                pressedWord=null;
                if(!accept){a.Button.ReleaseMouseCapture();e.Handled=true;}
            };
            a.Button.LostMouseCapture+=delegate{if(pressedWord==a)pressedWord=null;};
            a.Button.MouseEnter+=delegate{Hover(a);};a.Button.MouseLeave+=delegate{Hover(a);};
            head.MouseEnter+=delegate{Hover(a);};head.MouseLeave+=delegate{Hover(a);};
            Children.Add(a.Button);actors.Add(a);byId.Add(item.Term.Key,a);return a;
        }
        void Light(Actor a,bool on,bool immediate=false)
        {
            a.Button.Cursor=a.Item.Level!=0 || on ? Cursors.Hand : null;
            if(a.Lit==on && !immediate)return;
            a.Lit=on;
            if(on && a.Glow==null){
                a.Glow=new WordSurface.Highlight(a.Title){Range=new TextRange(a.Title.ContentStart,a.Title.ContentEnd)};
                a.Head.Children.Insert(0,a.Glow);
            }
            if(a.Glow!=null)a.Glow.Fade(on,immediate || !motion,a.Item.Level==0);
        }
        bool Armed(Actor a)
        {
            return dwelling==a&&!a.Exiting&&IsVisible&&a.Head.IsMouseOver&&WordSurface.HoverReady(hoverSince);
        }
        void ResetDwell(bool immediate=false)
        {
            centerHover.Stop();if(dwelling!=null)Light(dwelling,false,immediate);
            dwelling=null;hoverSince=0;
        }
        void Hover(Actor a)
        {
            bool center=a.Item.Level==0;
            bool over=!disposed && !a.Exiting && IsVisible && !orbiting && (center ? a.Head.IsMouseOver : a.Button.IsMouseOver);
            if(dwelling==a && (!over || !center))ResetDwell();
            if(!center || !over){Light(a,over);return;}
            if(dwelling==a){if(Armed(a))Light(a,true);return;}
            // Re-entering a fading center word starts a fresh dwell without reviving the old glow.
            if(a.Lit)Light(a,false);else Light(a,false,true);
            if(Mouse.LeftButton==MouseButtonState.Pressed)return;
            ResetDwell();dwelling=a;hoverSince=Stopwatch.GetTimestamp();
            centerHover.Interval=TimeSpan.FromMilliseconds(WordSurface.HoverMilliseconds);centerHover.Start();
        }
        static string WireKey(string a,string b){return String.CompareOrdinal(a,b)<0?a+"\t"+b:b+"\t"+a;}
        void Apply(FamilyAtlas.View next,string selected,bool animate)
        {
            if(disposed)return;
            double now=clock.Elapsed.TotalSeconds;
            Actor chosen;var newPan=animate&&selected!=null&&byId.TryGetValue(selected,out chosen)?pan+chosen.P:new Vector();
            foreach(var a in actors){a.P+=pan-newPan;a.Target+=pan-newPan;if(newPan.LengthSquared==0)a.V+=panV;}
            if(newPan.LengthSquared==0)panV=new Vector();pan=newPan;
            View=next;var poses=Positions(next);
            layoutPending=true;
            var active=new HashSet<string>();
            foreach(var item in next.Items){
                var p=poses[item.Term.Key];var target=new Vector(p.X*SpanX*(1-p.Z/760),p.Y*SpanY*(1-p.Z/760));Actor a;
                bool fresh=!byId.TryGetValue(item.Term.Key,out a);
                if(fresh){
                    a=Make(item);Actor parent;
                    var start=item.Parent!=null&&byId.TryGetValue(item.Parent,out parent)?parent.P:target;
                    a.P=target+(start-target)*.27;a.Z=p.Z-17;a.K=p.K*.93;
                }
                double lag=item.Level==2?.014+(item.Slot%2)*.012:(item.Slot%3)*.008;
                if(fresh||(a.Exiting&&a.A<.035))a.Reveal=now+.108+lag;else if(a.Exiting||a.A>.035)a.Reveal=0;
                a.Reflow=selected==null||item.Level==0?0:now+.046+(item.Level==2?.014:0);
                bool roleChanged=a.Item.Level!=item.Level||a.Exiting;
                a.Exiting=false;a.Item=item;a.Target=target;a.Depth=p.Z;a.Scale=p.K;
                if(roleChanged)Hover(a);
                string hint=model.Gloss(item.Term),kind=item.Term.Kind??(item.Edge.Role=="词基"?"词基":"");
                a.Meaning.Text=(String.IsNullOrEmpty(kind)?"":kind+" ")+hint+(item.Edge.Via==null?"":Environment.NewLine+"同词基 "+item.Edge.Via);
                a.Meaning.Visibility=a.Meaning.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
                a.Button.ToolTip=(item.Term.Text.Length>13||a.Meaning.Text.Length>16)?item.Term.Text+"  "+a.Meaning.Text:null;
                AutomationProperties.SetName(a.Button,item.Term.Text+" "+a.Meaning.Text);
                a.Button.MaxWidth=narrow?98:118;
                if(fresh){a.Button.Measure(new Size(a.Button.MaxWidth,double.PositiveInfinity));a.Size=a.Button.DesiredSize;}
                if(item.Parent!=null){
                    string key=WireKey(item.Parent,item.Term.Key);active.Add(key);Wire wire;
                    if(!wires.TryGetValue(key,out wire)){wire=new Wire{Reveal=now+.108+lag};wires.Add(key,wire);}
                    else if(wire.Target==0&&wire.A>.035)wire.Reveal=0;
                    wire.From=byId[item.Parent];wire.To=a;wire.Target=item.Level==1?.76:.55;
                }
            }
            foreach(var a in actors)if(!poses.ContainsKey(a.Item.Term.Key)&&!a.Exiting){
                a.Exiting=true;Hover(a);a.Reveal=a.Reflow=0;a.Button.IsHitTestVisible=a.Button.Focusable=false;
                Actor parent;var goal=a.Item.Parent!=null&&byId.TryGetValue(a.Item.Parent,out parent)?parent.Target:new Vector();
                a.Target=a.P+(goal-a.P)*.28;a.Depth=a.Z-16;a.Scale=a.K*.94;
            }
            foreach(var pair in wires)if(!active.Contains(pair.Key)){pair.Value.Target=0;pair.Value.Reveal=0;}
            if(!animate){
                foreach(var a in actors){a.P=a.Target;a.V=a.Correction=new Vector();a.Z=a.Depth;a.K=a.Scale;a.A=a.Exiting?0:1;a.Av=a.Zv=a.Kv=a.Reveal=a.Reflow=0;}
                foreach(var e in wires.Values){e.A=e.Target;e.V=e.Reveal=0;}
                Step(now,0,true);
            }else Wake();
        }
        void Wake(){if(rendering||disposed||!IsVisible)return;previous=clock.Elapsed.TotalSeconds;lastPresentation=TimeSpan.MinValue;rendering=true;CompositionTarget.Rendering+=Tick;}
        protected override Size ArrangeOverride(Size available)
        {
            var result=base.ArrangeOverride(available);
            bool changed=false;
            foreach(var a in actors){
                var size=a.Button.RenderSize;
                var title=a.Title.TranslatePoint(new Point(a.Title.ActualWidth/2,a.Title.ActualHeight/2),a.Button);
                if(a.Arranged && a.Size==size && a.TitleCenter==title)continue;
                if(a.Arranged && motion){
                    // Keep the last painted title in place when its caption wraps or changes role.
                    // Solve against the same viewport clamp used in AdvanceLayout.
                    var anchor=a.Transform.Matrix.Transform(a.TitleCenter);
                    double factor;
                    var baseline=Project(a,Math.Cos(orbit.X),Math.Sin(orbit.X),Math.Cos(orbit.Y),Math.Sin(orbit.Y),out factor);
                    double k=a.K*factor,hw=size.Width*k/2,hh=size.Height*k/2;
                    a.Correction=new Vector(anchor.X-pointer.X*a.Parallax*ParallaxX-Clamp(baseline.X,hw+2,ActualWidth-hw-2)+hw-title.X*k,
                        anchor.Y-pointer.Y*a.Parallax*ParallaxY-Clamp(baseline.Y,hh+2,ActualHeight-hh-2)+hh-title.Y*k);
                }
                a.Arranged=true;a.Size=size;a.TitleCenter=title;changed=true;
            }
            if(changed && View!=null && !disposed){
                layoutPending=true;Step(clock.Elapsed.TotalSeconds,0,!motion);Wake();
            }
            return result;
        }
        Point Project(Actor a,double c,double s,double cp,double sp,out double factor)
        {
            double x=a.P.X+pan.X,y=a.P.Y+pan.Y,z=a.Z*c-x*s,depth=z*cp+y*sp;
            factor=760/(760-depth);
            a.Parallax=Clamp(depth/17,-MaxDepth,MaxDepth);
            return new Point(ActualWidth*.5+(x*c+a.Z*s)*factor,ActualHeight*.5+(y*cp-z*sp)*factor);
        }
        void Stop(){if(rendering){rendering=false;CompositionTarget.Rendering-=Tick;}}
        void Tick(object sender,EventArgs e){
            var present=(RenderingEventArgs)e;
            if(lastPresentation==present.RenderingTime)return;
            lastPresentation=present.RenderingTime;
            double now=clock.Elapsed.TotalSeconds,dt=Clamp(now-previous,0,.12);previous=now;
            if(!Step(now,dt,!motion))Stop();
        }
        static bool Advance(ref double x,ref double v,double goal,double w,double dt,double eps)
        {
            double d=x-goal,c=v+w*d,f=Math.Exp(-w*dt);
            x=goal+(d+c*dt)*f;v=(v-w*c*dt)*f;
            if(Math.Abs(x-goal)<eps && Math.Abs(v)<eps*8){x=goal;v=0;return false;}return true;
        }
        static bool Advance(ref Vector x,ref Vector v,Vector goal,double rate,double dt,double eps=.035)
        {
            double xx=x.X,xy=x.Y,vx=v.X,vy=v.Y;bool moving=Advance(ref xx,ref vx,goal.X,rate,dt,eps);
            moving|=Advance(ref xy,ref vy,goal.Y,rate,dt,eps);x=new Vector(xx,xy);v=new Vector(vx,vy);return moving;
        }
        bool Step(double now,double dt,bool instant)
        {
            var old=pointer;
            if(instant){pointer=pointerGoal;pointerV=new Vector();}
            bool moving=false;
            if(pointer!=pointerGoal||pointerV.LengthSquared>0){
                double rate=trackingPointer?24:14;
                var dpi=VisualTreeHelper.GetDpi(this);
                // Bound the spring's integration time using its peak speed. A late presentation
                // can catch up over several frames without snapping or clipping its velocity.
                double speed=(pointerV.Length+rate*(pointer-pointerGoal).Length/Math.E)*MaxDepth*
                    Math.Max(ParallaxX*dpi.DpiScaleX,ParallaxY*dpi.DpiScaleY);
                moving=Advance(ref pointer,ref pointerV,pointerGoal,rate,Math.Min(dt,.70/speed),.00045);
            }
            bool layoutChanged=layoutPending;
            if(layoutChanged)layoutPending=AdvanceLayout(now,Math.Min(dt,.04),instant);
            if(layoutChanged||old!=pointer){
                // Move the retained labels and line endpoints together. The camera never reflows text.
                foreach(var a in drawn){
                    var box=a.LayoutBox;
                    box.Offset(pointer.X*a.Parallax*ParallaxX,pointer.Y*a.Parallax*ParallaxY);
                    a.Box=box;a.Screen=new Point(box.Left+box.Width/2,box.Top+box.Height/2);
                    double k=a.Size.Width==0?1:box.Width/a.Size.Width;
                    a.Transform.Matrix=new Matrix(k,0,0,k,box.Left,box.Top);
                }
                lines.InvalidateVisual();
            }
            return moving||layoutPending;
        }
        bool AdvanceLayout(double now,double dt,bool instant)
        {
            bool moving=Advance(ref pan,ref panV,new Vector(),11.5,dt);
            orbit+=(orbitGoal-orbit)*(instant?1:1-Math.Exp(-dt*19));
            moving|=(orbit-orbitGoal).LengthSquared>.0000001;
            double c=Math.Cos(orbit.X),s=Math.Sin(orbit.X),cp=Math.Cos(orbit.Y),sp=Math.Sin(orbit.Y);
            for(int i=actors.Count-1;i>=0;i--){
                var a=actors[i];double move=Clamp(now-a.Reflow,0,dt),fade=Clamp(now-a.Reveal,0,dt);
                moving|=Advance(ref a.P,ref a.V,a.Target,13.5,move);
                moving|=Advance(ref a.Z,ref a.Zv,a.Depth,13.5,move,.035);
                moving|=Advance(ref a.K,ref a.Kv,a.Scale,13.5,move,.0007);
                moving|=Advance(ref a.A,ref a.Av,a.Exiting?0:1,a.Exiting?16:14,fade,.0007);
                if(a.Exiting&&a.A<.003){Children.Remove(a.Button);actors.RemoveAt(i);byId.Remove(a.Item.Term.Key);continue;}
                double factor;
                a.Screen=Project(a,c,s,cp,sp,out factor);
                a.Button.Opacity=Clamp(a.A,0,1);a.Button.IsHitTestVisible=a.Button.Focusable=!a.Exiting&&a.A>.25;
                double blur=(1-a.A)*1.7;
                if(blur>.08 && motion){if(a.Blur==null)a.Blur=new BlurEffect();a.Blur.Radius=blur;if(a.Button.Effect==null)a.Button.Effect=a.Blur;}
                else if(a.Button.Effect!=null)a.Button.Effect=null;
                double k=a.K*factor;a.Box=new Rect(0,0,a.Size.Width*k,a.Size.Height*k);
            }
            drawn.Clear();
            for(int layer=0;layer<=3;layer++)foreach(var a in actors)if((a.Exiting?3:a.Item.Level)==layer){
                var p=a.Screen;double hw=a.Box.Width/2,hh=a.Box.Height/2;
                p.X=Clamp(p.X,hw+2,ActualWidth-hw-2);p.Y=Clamp(p.Y,hh+2,ActualHeight-hh-2);
                var baseBox=new Rect(p.X-hw,p.Y-hh,hw*2,hh*2);
                var dest=Avoid(a,baseBox);
                a.Correction+=(dest-a.Correction)*(instant?1:1-Math.Exp(-dt*25));
                moving|=(a.Correction-dest).LengthSquared>.007;
                baseBox.Offset(a.Correction);a.Box=a.LayoutBox=baseBox;drawn.Add(a);
            }
            expired.Clear();foreach(var pair in wires){
                var e=pair.Value;moving|=Advance(ref e.A,ref e.V,e.Target,e.Target==0?17:14,Clamp(now-e.Reveal,0,dt),.001);
                if((e.Target==0&&e.A<.004)||e.From.Exiting&&e.From.A<.003||e.To.Exiting&&e.To.A<.003)expired.Add(pair.Key);
            }
            foreach(string key in expired)wires.Remove(key);
            return moving;
        }
        bool Fits(Rect box)
        {
            foreach(var a in drawn)if(a.A>.44&&box.IntersectsWith(a.Box))return false;return true;
        }
        Vector Avoid(Actor actor,Rect box)
        {
            if(actor.A<=.44)return new Vector();
            box.Inflate(2,2);if(Fits(box))return new Vector();
            double best=Double.PositiveInfinity;var result=new Vector();
            foreach(var a in drawn){if(a.A<=.44)continue;
                for(int side=0;side<4;side++){
                    var delta=side==0?new Vector(a.Box.Left-box.Right-1,0):side==1?new Vector(a.Box.Right-box.Left+1,0):
                        side==2?new Vector(0,a.Box.Top-box.Bottom-1):new Vector(0,a.Box.Bottom-box.Top+1);
                    var candidate=box;candidate.Offset(delta);
                    if(candidate.Left<0||candidate.Top<0||candidate.Right>ActualWidth||candidate.Bottom>ActualHeight||!Fits(candidate))continue;
                    double cost=delta.LengthSquared+.75*(delta-actor.Correction).LengthSquared;
                    if(cost<best){best=cost;result=delta;}
                }
            }return result;
        }
        static bool Axis(double origin,double delta,double min,double max,ref double lo,ref double hi)
        {
            if(Math.Abs(delta)<.001)return origin>=min&&origin<=max;
            double a=(min-origin)/delta,b=(max-origin)/delta;
            lo=Math.Max(lo,Math.Min(a,b));hi=Math.Min(hi,Math.Max(a,b));return lo<hi;
        }
        void DrawWires(DrawingContext dc)
        {
            if(gaps.Length<drawn.Count)Array.Resize(ref gaps,drawn.Count*2);
            foreach(var wire in wires.Values){
                double opacity=wire.A*Math.Min(wire.From.A,wire.To.A);if(opacity<.005)continue;
                var p=wire.From.Screen;var d=wire.To.Screen-p;int count=0;
                foreach(var a in drawn){
                    double w=a==wire.From||a==wire.To?1:Clamp((a.A-.15)/.73,0,1);w=w*w*(3-2*w);
                    if(w<=0)continue;
                    double x=(a.Box.Width/2+2)*w,y=a.Box.Height/2*w,lo=0,hi=1;
                    if(!Axis(p.X,d.X,a.Screen.X-x,a.Screen.X+x,ref lo,ref hi)||!Axis(p.Y,d.Y,a.Screen.Y-y,a.Screen.Y+y,ref lo,ref hi))continue;
                    int i=count++;while(i>0&&gaps[i-1].Start>lo){gaps[i]=gaps[i-1];i--;}gaps[i]=new Gap{Start=lo,End=hi};
                }
                double at=0;dc.PushOpacity(opacity);
                for(int i=0;i<count;i++){if(gaps[i].Start>at)dc.DrawLine(wirePen,p+at*d,p+gaps[i].Start*d);at=Math.Max(at,gaps[i].End);}
                if(at<1)dc.DrawLine(wirePen,p+at*d,p+d);dc.Pop();
            }
        }
    }
}
