using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Pisces
{
    // The header owns pointer capture. All reading surfaces are native selectable text.
    internal sealed class ScreenReaderPanel : Panel
    {
        sealed class SelectableText : RichTextBox
        {
            [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr handle,int message,IntPtr wParam,IntPtr lParam);
            int documentHeight;
            internal SelectableText(){ContentsResized+=delegate(object sender,ContentsResizedEventArgs e){documentHeight=e.NewRectangle.Height;};}
            internal int HeightFor(int width)
            {
                Width=width;
                SendMessage(Handle,0x0441,IntPtr.Zero,IntPtr.Zero); // EM_REQUESTRESIZE includes wrapped lines and font fallback.
                return Math.Max(Font.Height,documentHeight)+3;
            }
            internal void SetContent(string value)
            {
                Text=value;SelectAll();SelectionFont=Font;SelectionColor=ForeColor;Select(0,0);
            }
            internal void Tint(string fragment,Color ink)
            {
                if(String.IsNullOrEmpty(fragment))return;
                int offset=Text.IndexOf(fragment,StringComparison.Ordinal);
                if(offset<0)return;
                Select(offset,fragment.Length);SelectionColor=ink;Select(0,0);
            }
        }
        readonly SelectableText summary,body,keys;
        readonly Button toggle,original,translated;
        readonly ToolTip tips=new ToolTip();
        RecentBlock[] blocks;
        int[] starts;
        Point? placedCorner,dragOffset;
        string title,shortcut;
        bool expanded,showOriginal;
        float scale=1;
        Font normal,small,strong;
        internal bool ButtonFocused {get{return toggle.Focused || original.Focused || translated.Focused;}}
        readonly bool contrast=SystemInformation.HighContrast;
        Color Surface {get{return contrast?SystemColors.Window:ScreenChrome.Paper;}}
        Color Heading {get{return contrast?SystemColors.Highlight:ScreenChrome.Ink;}}
        Color HeadingText {get{return contrast?SystemColors.HighlightText:Color.White;}}
        Color Ink {get{return contrast?SystemColors.WindowText:ScreenChrome.Ink;}}
        Color Muted {get{return contrast?SystemColors.WindowText:ScreenChrome.Muted;}}
        int Px(int value){return (int)Math.Round(value*scale);}

        internal ScreenReaderPanel()
        {
            DoubleBuffered=true;BackColor=Surface;AccessibleName="屏幕翻译面板";
            summary=TextField("翻译状态与用量");body=TextField("可划词的正文");keys=TextField("操作快捷键");
            summary.ScrollBars=RichTextBoxScrollBars.Vertical;
            body.ScrollBars=RichTextBoxScrollBars.Vertical;
            keys.ForeColor=Muted;
            toggle=ActionButton("展开译文",delegate{if(expanded)Collapse();else OpenBlock(0);});
            original=ActionButton("原文",delegate{ShowSide(true);});
            translated=ActionButton("译文",delegate{ShowSide(false);});
            toggle.ForeColor=HeadingText;toggle.BackColor=contrast?Heading:Color.FromArgb(81,67,105);
            if(contrast){toggle.FlatAppearance.BorderSize=1;toggle.FlatAppearance.BorderColor=HeadingText;}
            tips.SetToolTip(this,"拖动标题栏移动面板");
            AccessibleDescription="拖动标题栏移动面板。正文支持鼠标和键盘选择。";
            Controls.AddRange(new Control[]{toggle,translated,original,summary,body,keys});
        }
        SelectableText TextField(string name)
        {
            return new SelectableText{AccessibleName=name,ReadOnly=true,DetectUrls=false,AutoWordSelection=false,
                BorderStyle=BorderStyle.None,BackColor=Surface,ForeColor=Ink,HideSelection=false,
                ScrollBars=RichTextBoxScrollBars.None,Multiline=true,WordWrap=true,Cursor=Cursors.IBeam};
        }
        Button ActionButton(string label,Action click)
        {
            var button=new Button{Text=label,AccessibleName=label,FlatStyle=FlatStyle.Flat,
                BackColor=Surface,ForeColor=Ink,UseVisualStyleBackColor=false,Cursor=Cursors.Hand,Padding=Padding.Empty};
            button.SizeChanged+=delegate{
                var old=button.Region;
                using(var outline=ScreenChrome.Round(button.ClientRectangle,Px(6)))button.Region=new Region(outline);
                if(old!=null)old.Dispose();
            };
            button.FlatAppearance.BorderSize=0;button.Click+=delegate{click();};return button;
        }
        internal void Configure(float dpiScale,string selectKey)
        {
            scale=dpiScale;shortcut=selectKey;
            normal=new Font("Microsoft YaHei UI",14f*scale,GraphicsUnit.Pixel);
            small=new Font("Microsoft YaHei UI",12f*scale,GraphicsUnit.Pixel);
            strong=new Font("Microsoft YaHei UI",15f*scale,FontStyle.Bold,GraphicsUnit.Pixel);
            Font=small;body.Font=normal;
            LayoutCard();
        }
        internal void UpdateState(string scope,string status,string usage,RecentBlock[] result,int missing)
        {
            title=scope;blocks=result;
            if(result==null){expanded=false;showOriginal=false;body.Clear();}
            string line=String.IsNullOrEmpty(status) && missing>0?missing+" 段可在正文中查看":status;
            summary.SetContent(String.Join("\n",new[]{line,usage}.Where(value=>!String.IsNullOrEmpty(value))));
            LayoutCard();
        }
        internal void OpenBlock(int index)
        {
            if(blocks==null || blocks.Length==0)return;
            expanded=true;showOriginal=false;
            FillBody(index);
        }
        void ShowSide(bool source)
        {
            if(showOriginal==source)return;
            int index=Array.BinarySearch(starts,body.SelectionStart);
            showOriginal=source;FillBody(index<0?Math.Max(0,~index-1):index);
        }
        void FillBody(int index)
        {
            var entries=blocks.Select(b=>(showOriginal?b.Original:b.Translated).Replace("\r\n","\n").Replace('\r','\n')).ToArray();
            starts=new int[entries.Length];
            for(int i=1;i<starts.Length;i++)starts[i]=starts[i-1]+entries[i-1].Length+1;
            body.SetContent(String.Join("\n",entries));
            LayoutCard();
            body.Focus();body.Select(Math.Min(starts[index],body.TextLength),0);body.ScrollToCaret();
        }
        void Collapse(){expanded=false;body.Select(0,0);LayoutCard();toggle.Focus();}
        internal void LayoutCard()
        {
            if(Parent==null || small==null || Parent.ClientSize.Width<2 || Parent.ClientSize.Height<2)return;
            var room=Parent.ClientSize;
            int gap=Math.Min(Px(16),Math.Min(room.Width,room.Height)/12),pad=Px(14);
            int w=Math.Min(Px(365),room.Width-2*gap),inner=Math.Max(1,w-2*pad);
            int head=Px(42),y=head+Px(9);
            toggle.Visible=blocks!=null && blocks.Length>0;
            toggle.Text=expanded?"收起  ▴":"展开译文  ▾";toggle.AccessibleName=expanded?"收起正文":"展开译文";
            toggle.SetBounds(w-pad-Px(82),Px(7),Px(82),Px(28));
            bool hasSummary=summary.TextLength>0;
            summary.Visible=hasSummary;
            if(hasSummary){
                summary.SetBounds(pad,y,inner,Math.Min(summary.HeightFor(inner),Math.Min(Px(90),Math.Max(Px(32),room.Height/3))));
                y=summary.Bottom+Px(7);
            }
            translated.Visible=original.Visible=body.Visible=expanded;
            const string gestures="空格  看原图     Shift＋拖动  框选     Esc  退出";
            string help=expanded?"选中文字后按 "+shortcut+" 划词翻译\n"+gestures:gestures;
            if(keys.Text!=help){
                keys.SetContent(help);
                foreach(string key in new[]{shortcut,"空格","Shift＋拖动","Esc"})keys.Tint(key,contrast?Ink:ScreenChrome.Accent);
            }
            int footer=keys.HeightFor(inner);
            if(expanded){
                translated.SetBounds(pad,y,Px(50),Px(25));original.SetBounds(translated.Right+Px(3),y,Px(50),Px(25));
                foreach(var tab in new[]{translated,original}){
                    bool active=(tab==original)==showOriginal;
                    tab.BackColor=active?(contrast?SystemColors.Highlight:Color.FromArgb(232,225,246)):Surface;
                    tab.ForeColor=active?(contrast?SystemColors.HighlightText:ScreenChrome.Accent):Muted;
                }
                y=original.Bottom+Px(7);
                int height=Math.Max(1,Math.Min(Math.Min(Px(192),Math.Max(Px(55),body.HeightFor(inner))),room.Height-2*gap-y-footer-Px(20)));
                body.SetBounds(pad,y,inner,height);y=body.Bottom+Px(10);
            }
            keys.SetBounds(pad,y,inner,footer);
            int h=Math.Min(room.Height,keys.Bottom+Px(8));
            var corner=placedCorner ?? new Point(room.Width-gap,room.Height-gap);
            SetBounds(Math.Max(0,Math.Min(room.Width-w,corner.X-w)),Math.Max(0,Math.Min(room.Height-h,corner.Y-h)),w,h);
            Invalidate();
        }
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if(Width<1 || Height<1)return;
            var old=Region;using(var path=ScreenChrome.Round(ClientRectangle,Px(11)))Region=new Region(path);
            if(old!=null)old.Dispose();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var fill=new SolidBrush(Heading))g.FillRectangle(fill,0,0,Width,Px(42));
            using(var dot=new SolidBrush(contrast?HeadingText:ScreenChrome.Light)){
                for(int col=0;col<2;col++)for(int row=0;row<3;row++)
                    g.FillEllipse(dot,Px(15+5*col),Px(15+5*row),Px(2)+1,Px(2)+1);
            }
            if(strong!=null){
                string caption=title??"屏幕翻译";
                var flags=TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis;
                TextRenderer.DrawText(g,caption,strong,new Rectangle(Px(31),0,Width-Px(130),Px(42)),HeadingText,flags);
                if(blocks!=null){
                    int x=Px(39)+TextRenderer.MeasureText(g,caption,strong,Size.Empty,TextFormatFlags.NoPadding).Width;
                    if(toggle.Left>x+Px(40))TextRenderer.DrawText(g,blocks.Length+" 段",small,new Rectangle(x,Px(1),toggle.Left-x,Px(42)),
                        contrast?HeadingText:ScreenChrome.Light,flags);
                }
            }
            if(expanded)using(var rule=new Pen(contrast?Ink:Color.FromArgb(223,218,231)))g.DrawLine(rule,Px(14),keys.Top-Px(5),Width-Px(14),keys.Top-Px(5));
            using(var edge=new Pen(contrast?Ink:Color.FromArgb(170,157,188)))
            using(var path=ScreenChrome.Round(new Rectangle(0,0,Width-1,Height-1),Px(11)))g.DrawPath(edge,path);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if(e.Button!=MouseButtons.Left || e.Y>=Px(42))return;
            dragOffset=e.Location;Capture=true;Cursor=Cursors.SizeAll;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if(!dragOffset.HasValue){Cursor=e.Y<Px(42)?Cursors.SizeAll:Cursors.Default;return;}
            var p=Parent.PointToClient(PointToScreen(e.Location));var offset=dragOffset.Value;
            int x=Math.Max(0,Math.Min(Parent.ClientSize.Width-Width,p.X-offset.X));
            int y=Math.Max(0,Math.Min(Parent.ClientSize.Height-Height,p.Y-offset.Y));
            Location=new Point(x,y);placedCorner=new Point(Right,Bottom);
        }
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);if(e.Button==MouseButtons.Left)Capture=false;}
        protected override void OnMouseCaptureChanged(EventArgs e){base.OnMouseCaptureChanged(e);if(!Capture)dragOffset=null;}

        internal Reading ReadSelection(bool expandWords)
        {
            var field=new[]{body,summary,keys}.FirstOrDefault(box=>box.Visible && box.Focused && box.SelectionLength>0);
            if(field==null)return null;
            string text=field.Text,selected=field.SelectedText;
            if(String.IsNullOrWhiteSpace(selected))return null;
            if(selected.Length>SelectionCapture.MaxSelection){
                tips.Show("选区超过 "+SelectionCapture.MaxSelection+" 字，请缩短后再翻译。",field,0,0,2500);return null;
            }
            int start=field.SelectionStart,end=Math.Min(text.Length,start+field.SelectionLength);
            var begin=field.GetPositionFromCharIndex(start);
            var last=field.GetPositionFromCharIndex(end);
            var anchor=field.PointToScreen(new Point(Math.Max(0,Math.Min(field.ClientSize.Width-1,begin.X)),
                Math.Max(0,Math.Min(field.ClientSize.Height-1,begin.Y+field.Font.Height))));
            var reading=new Reading{Selection=selected,Before="",After="",Anchor=anchor,SourceWindow=Parent.Handle,UsageActivity="截图内划词"};
            if(begin.Y==last.Y && last.X!=begin.X && field.ClientRectangle.Contains(begin) && field.ClientRectangle.Contains(last)){
                reading.SelectionBounds=field.RectangleToScreen(new Rectangle(Math.Min(begin.X,last.X),begin.Y,Math.Abs(last.X-begin.X),field.Font.Height));
            }
            if(selected.IndexOfAny(new[]{'\r','\n'})<0){
                int left=Math.Max(0,start-SelectionCapture.MaxContext),right=Math.Min(text.Length,end+SelectionCapture.MaxContext);
                var before=text.Substring(left,start-left);var after=text.Substring(end,right-end);
                reading.Before=before.Substring(before.LastIndexOf('\n')+1);
                int stop=after.IndexOf('\n');reading.After=stop<0?after:after.Substring(0,stop);
                if(expandWords)WordBoundaries.Complete(null,reading);
                SentenceContext.Trim(reading);
            }
            return reading;
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                foreach(Control c in new Control[]{this,toggle,original,translated})
                {
                    if(c!=null && c.Region!=null){var r=c.Region;c.Region=null;r.Dispose();}
                }
                tips.Dispose();
            }
            base.Dispose(disposing);
            if(disposing){if(normal!=null)normal.Dispose();if(small!=null)small.Dispose();if(strong!=null)strong.Dispose();}
        }
    }
}
