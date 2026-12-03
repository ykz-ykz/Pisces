using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Pisces
{
    // All drawing coordinates are relative to the selected monitor's unscaled bitmap.
    internal sealed class FrozenScreen : Form
    {
        readonly Rectangle screenBounds;
        readonly Bitmap frame;
        readonly Func<ImageBlock[],string,CancellationToken,Task<Gemini.Answer>> translate;
        readonly Rectangle initialArea;
        RecentTranslation recent;
        readonly string firstLanguage,secondLanguage;
        Rectangle[] recognized;
        Point? cropOrigin;
        Rectangle cropArea;
        readonly TaskCompletionSource<bool> closed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly System.Windows.Forms.Timer animation=new System.Windows.Forms.Timer {Interval=16};
        readonly Stopwatch fade=new Stopwatch();
        readonly ToolTip tip=new ToolTip {ShowAlways=true,AutoPopDelay=15000};
        readonly ScreenReaderPanel panel=new ScreenReaderPanel();
        readonly List<ImageBlock> unplaced=new List<ImageBlock>();
        sealed class ScreenLabel
        {
            public Rectangle Bounds;
            public Bitmap Face;
            public string Overflow;
            public int BlockIndex;
        }
        // Painting runs from back to front; pointer hit testing uses the reverse order.
        readonly List<ScreenLabel> labels=new List<ScreenLabel>();
        ScreenLabel hover,pressed;
        Point grabOffset;
        Rectangle clickArea;
        bool dragging;
        CancellationTokenSource pending;
        string notice="正在本地识别文字…";
        string usageLine;
        internal bool ShowUsage {get;set;}
        float scale=1;
        bool peek;
        Control peekFocus;
        string scope;
        internal string SelectKey {get;set;}
        internal Task ClosedTask { get {return closed.Task;} }
        internal Rectangle MonitorBounds { get {return screenBounds;} }

        internal FrozenScreen(Rectangle bounds,Bitmap snapshot,Rectangle area,string first,string second,Func<ImageBlock[],string,CancellationToken,Task<Gemini.Answer>> translator)
        {
            screenBounds=bounds; frame=snapshot;initialArea=area;firstLanguage=first;secondLanguage=second;translate=translator;
            FormBorderStyle=FormBorderStyle.None;
            AutoScaleMode=AutoScaleMode.None;
            StartPosition=FormStartPosition.Manual;
            Bounds=bounds;
            DoubleBuffered=true;
            TopMost=true; ShowInTaskbar=false; KeyPreview=true;
            Text="Pisces · 屏幕翻译";
            Controls.Add(panel);
            animation.Tick+=delegate {
                if(fade.ElapsedMilliseconds>=160)animation.Stop();
                // Only the translated blocks change during the fade. Repainting just their
                // rectangles avoids redrawing the whole frozen monitor every 16 ms.
                foreach(var label in labels)Invalidate(label.Bounds);
            };
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Native.SetWindowPos(Handle,new IntPtr(-1),screenBounds.X,screenBounds.Y,screenBounds.Width,screenBounds.Height,0);
            using(var g=CreateGraphics())scale=Native.MonitorScale(screenBounds,g.DpiX/96f);
            panel.Configure(scale,SelectKey);
            Activate();
            await TranslateArea(initialArea);
        }
        async Task TranslateArea(Rectangle selection)
        {
            if(pending!=null)pending.Cancel();
            EndPress();ClearHover();
            animation.Stop();recent=null;recognized=null;usageLine=null;
            foreach(var label in labels)label.Face.Dispose();
            labels.Clear();unplaced.Clear();
            string activity=selection.IsEmpty?"整屏翻译":"框选翻译";
            scope=activity;
            var area=selection.IsEmpty?new Rectangle(Point.Empty,frame.Size):selection;
            notice="正在本地识别文字…";RefreshPanel();Invalidate();
            using(var operation=new CancellationTokenSource())
            {
                pending=operation;
                var token=operation.Token;
                try
                {
                    // OCR owns its copy so Esc can close the window while Windows finishes recognition.
                    var copy=frame.Clone(area,PixelFormat.Format24bppRgb);
                    var blocks=await Task.Run(async delegate{using(copy)return await ScreenOcr.Read(copy,firstLanguage,secondLanguage,token).ConfigureAwait(false);});
                    token.ThrowIfCancellationRequested();
                    foreach(var block in blocks)block.ScreenBounds.Offset(area.Location);
                    recognized=blocks.Select(b=>b.ScreenBounds).ToArray();
                    notice="正在翻译 "+blocks.Length+" 个文本块…";RefreshPanel();Invalidate();
                    var answer=await translate(blocks,activity,token);
                    token.ThrowIfCancellationRequested();
                    var result=answer.Translation;
                    recent=RecentTranslation.Screen(activity,firstLanguage,secondLanguage,screenBounds,area,blocks,result.blocks);
                    RecentStore.Local.Save(recent);
                    if(ShowUsage)usageLine=answer.Tokens.ScreenLabel();
                    BuildLabels(result.blocks);
                    notice="";
                    RefreshPanel();
                    if(!peek && !cropOrigin.HasValue && labels.Count==0)panel.OpenBlock(0);
                    if(SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast){fade.Restart();animation.Start();}
                }
                catch(Exception ex)
                {
                    if(token.IsCancellationRequested)return;
                    var tokens=ex.Data[typeof(Gemini.Usage)] as Gemini.Usage;
                    if(ShowUsage && tokens!=null)usageLine=tokens.ScreenLabel();
                    notice=ex is OperationCanceledException ? "翻译超时，请退出后重试" :
                        ex is System.Net.Http.HttpRequestException ? "无法连接翻译 API" :
                        ex is InvalidOperationException || ex is ArgumentException ? ex.Message : "无法显示译文，请重新框选";
                    RefreshPanel();
                }
                finally {if(pending==operation){pending=null;recognized=null;if(!IsDisposed && !token.IsCancellationRequested)Invalidate();}}
            }
        }

        void RefreshPanel()
        {
            panel.UpdateState(scope,notice,usageLine,recent==null?null:recent.Blocks,unplaced.Count);
            panel.Visible=!peek && !cropOrigin.HasValue;
        }
        internal Reading ReadPanelSelection(bool expandWords){return panel.ReadSelection(expandWords);}

        Color Paper(Rectangle r)
        {
            // A dominant edge colour resists both glyphs and the occasional icon in a label.
            var samples=new List<Color>(28);
            for(int i=1;i<=7;i++)
            {
                int x=r.Left+(r.Width-1)*i/8, y=r.Top+(r.Height-1)*i/8;
                samples.Add(frame.GetPixel(x,r.Top));samples.Add(frame.GetPixel(x,r.Bottom-1));
                samples.Add(frame.GetPixel(r.Left,y));samples.Add(frame.GetPixel(r.Right-1,y));
            }
            var group=samples.GroupBy(c=>(c.R>>5)*64+(c.G>>5)*8+(c.B>>5)).OrderByDescending(g=>g.Count()).First();
            return Color.FromArgb((int)group.Average(c=>c.R),(int)group.Average(c=>c.G),(int)group.Average(c=>c.B));
        }

        void BuildLabels(ImageBlock[] blocks)
        {
            using(var format=new StringFormat {Trimming=StringTrimming.EllipsisCharacter,LineAlignment=StringAlignment.Center})
            {
                for(int i=0;i<blocks.Length;i++)
                {
                    var block=blocks[i];
                    var r=block.ScreenBounds;
                    if(r.Width<10*scale || r.Height<8*scale){unplaced.Add(block);continue;}
                    var bg=Paper(r);
                    if(labels.Any(previous=>{
                        var other=previous.Bounds;
                        var overlap=Rectangle.Intersect(other,r);
                        return (long)overlap.Width*overlap.Height>.35*Math.Min((long)other.Width*other.Height,(long)r.Width*r.Height);
                    })){unplaced.Add(block);continue;}
                    var label=new ScreenLabel {BlockIndex=i,Bounds=r,Face=new Bitmap(r.Width,r.Height,PixelFormat.Format32bppPArgb)};
                    labels.Add(label);
                    var fg=(bg.R*299+bg.G*587+bg.B*114)>145000 ? Color.FromArgb(23,26,32) : Color.White;
                    int inset=Math.Min((int)Math.Ceiling(scale*2),r.Width/6);
                    var inside=new RectangleF(inset,0,r.Width-2*inset,r.Height);
                    float min=Math.Min(11*scale,r.Height*.72f);
                    float fontSize=Math.Max(min,Math.Min(20*scale,r.Height*.72f));
                    using(var g=Graphics.FromImage(label.Face))
                    using(var ink=new SolidBrush(fg))
                    {
                        g.Clear(bg);
                        g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                        for(;;)
                        {
                            using(var font=new Font("Microsoft YaHei UI",fontSize,FontStyle.Regular,GraphicsUnit.Pixel))
                            {
                                var measured=g.MeasureString(block.text,font,(int)inside.Width,format);
                                bool fits=measured.Height<=inside.Height+1 && measured.Width<=inside.Width+1;
                                if(fits || fontSize<=min){
                                    if(!fits)label.Overflow=block.text;
                                    g.DrawString(block.text,font,ink,inside,format);
                                    break;
                                }
                            }
                            fontSize=Math.Max(min,fontSize-scale);
                        }
                    }
                }
            }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            if(frame==null)return;
            // Copy only the invalidated part of the frozen frame, pixel for pixel.
            var dirty=Rectangle.Intersect(e.ClipRectangle,new Rectangle(Point.Empty,frame.Size));
            if(!dirty.IsEmpty)g.DrawImage(frame,dirty,dirty,GraphicsUnit.Pixel);
            if(cropOrigin.HasValue){
                ScreenChrome.Frame(g,cropArea,scale,true);
                return;
            }
            if(peek)return;
            if(recognized!=null)using(var pen=new Pen(Color.FromArgb(200,ScreenChrome.Accent),Math.Max(1,scale)))
                foreach(var r in recognized)g.DrawRectangle(pen,r);
            using(var opacity=animation.Enabled ? new ImageAttributes() : null)
            {
                if(opacity!=null)opacity.SetColorMatrix(new ColorMatrix {Matrix33=Math.Min(1,fade.ElapsedMilliseconds/160f)});
                foreach(var label in labels)
                {
                    var r=label.Bounds;
                    if(!r.IntersectsWith(e.ClipRectangle))continue;
                    if(opacity==null)g.DrawImageUnscaled(label.Face,r.Location);
                    else g.DrawImage(label.Face,r,0,0,r.Width,r.Height,GraphicsUnit.Pixel,opacity);
                }
            }
            if(hover!=null && !dragging)ScreenChrome.Frame(g,hover.Bounds,scale,false);
        }
        ScreenLabel LabelAt(Point point){return labels.FindLast(label=>label.Bounds.Contains(point));}
        void ClearHover()
        {
            if(hover!=null){Invalidate(Rectangle.Inflate(hover.Bounds,3,3));tip.Hide(this);hover=null;}
            Cursor=Cursors.Default;
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if(e.Button==MouseButtons.Right){Close();return;}
            if(peek || e.Button!=MouseButtons.Left)return;
            ClearHover();
            if((ModifierKeys & Keys.Shift)!=0){
                panel.Hide();cropOrigin=e.Location;cropArea=Rectangle.Empty;Capture=true;Cursor=Cursors.Cross;Invalidate();return;
            }
            Focus();
            pressed=LabelAt(e.Location);
            if(pressed==null)return;
            grabOffset=new Point(e.X-pressed.Bounds.X,e.Y-pressed.Bounds.Y);
            var slop=SystemInformation.DragSize;
            clickArea=new Rectangle(e.X-slop.Width/2,e.Y-slop.Height/2,slop.Width,slop.Height);
            dragging=false;
            Capture=true;
            Cursor=Cursors.SizeAll;
        }
        void MovePressed(Point point)
        {
            if(!dragging)
            {
                if(clickArea.Contains(point))return;
                dragging=true;
                labels.Remove(pressed);
                labels.Add(pressed);
                Invalidate(pressed.Bounds);
            }
            var old=pressed.Bounds;
            var next=new Point(Math.Max(0,Math.Min(frame.Width-old.Width,point.X-grabOffset.X)),
                               Math.Max(0,Math.Min(frame.Height-old.Height,point.Y-grabOffset.Y)));
            if(next==old.Location)return;
            pressed.Bounds=new Rectangle(next,old.Size);
            Invalidate(old);
            Invalidate(pressed.Bounds);
        }
        void EndPress()
        {
            if(pressed==null)return;
            if(dragging && recent!=null){
                var rect=pressed.Bounds;rect.Offset(screenBounds.Location);
                recent.Blocks[pressed.BlockIndex].Moved=RecentBlock.Pixels(rect);
                RecentStore.Local.Save(recent);
            }
            pressed=null;dragging=false;
            if(Capture)Capture=false;
            ClearHover();
        }
        protected override async void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if(e.Button==MouseButtons.Left && cropOrigin.HasValue){
                var area=Snip.RegionTo(cropOrigin.Value,e.Location,ClientRectangle);
                cropOrigin=null;Capture=false;Cursor=Cursors.Default;Invalidate();
                panel.Visible=!peek;
                if(area.Width>=5 && area.Height>=5)await TranslateArea(area);
                return;
            }
            if(e.Button!=MouseButtons.Left || pressed==null)return;
            MovePressed(e.Location);
            int index=dragging?-1:pressed.BlockIndex;
            EndPress();
            if(index>=0)panel.OpenBlock(index);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if(cropOrigin.HasValue){cropArea=Snip.RegionTo(cropOrigin.Value,e.Location,ClientRectangle);Invalidate();return;}
            if(pressed!=null){MovePressed(e.Location);return;}
            var hit=peek ? null : LabelAt(e.Location);
            if(hit!=hover)
            {
                ClearHover();hover=hit;
                if(hit!=null)Invalidate(Rectangle.Inflate(hit.Bounds,3,3));
                if(hit!=null && hit.Overflow!=null)tip.Show(hit.Overflow,this,e.X+12,Math.Min(ClientSize.Height-32,e.Y+20),15000);
            }
            Cursor=hit!=null ? Cursors.SizeAll : Cursors.Default;
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            if(pressed==null)ClearHover();
            base.OnMouseLeave(e);
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if(!Capture){EndPress();if(cropOrigin.HasValue){cropOrigin=null;panel.Visible=!peek;Cursor=Cursors.Default;Invalidate();}}
            base.OnMouseCaptureChanged(e);
        }
        void Peek(bool value)
        {
            if(peek==value)return;
            EndPress();ClearHover();peek=value;
            if(value)peekFocus=panel.ContainsFocus?ActiveControl:null;
            panel.Visible=!peek && !cropOrigin.HasValue;
            if(!value && peekFocus!=null){
                if(peekFocus.Visible && Native.GetForegroundWindow()==Handle)peekFocus.Focus();
                peekFocus=null;
            }
            Invalidate();
        }
        protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
        {
            if(keyData==Keys.Escape){Close();return true;}
            return base.ProcessCmdKey(ref msg,keyData);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if(e.KeyCode==Keys.Escape){Close();e.SuppressKeyPress=true;return;}
            if(e.KeyData==Keys.Space && !panel.ButtonFocused){Peek(true);e.SuppressKeyPress=true;return;}
            base.OnKeyDown(e);
        }
        protected override void OnKeyUp(KeyEventArgs e)
        {
            if(e.KeyCode==Keys.Space){Peek(false);e.Handled=true;return;}
            base.OnKeyUp(e);
        }
        protected override void OnDeactivate(EventArgs e){EndPress();ClearHover();Peek(false);base.OnDeactivate(e);}
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if(m.Msg==0x007e && Visible)Close();
        }
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            EndPress();
            if(pending!=null)pending.Cancel();
            base.OnFormClosed(e);
            closed.TrySetResult(true);
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing){
                animation.Dispose();tip.Dispose();
                foreach(var label in labels)label.Face.Dispose();
                labels.Clear();frame.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
