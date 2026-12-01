using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Drawing=System.Drawing;

namespace Pisces
{
    internal static class WorkspaceSelection
    {
        internal static Reading Read(Window window,IntPtr hwnd,Drawing.Point cursor,bool expandWords)
        {
            var focused=Keyboard.FocusedElement as DependencyObject;
            if(focused==null || Window.GetWindow(focused)!=window)return null;
            DependencyObject node=focused;
            while(node!=null && !(node is TextBox) && !(node is RichTextBox)){
                if(node is PasswordBox)return null;
                node=node is Visual?VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node);
            }
            var field=node as TextBox;
            var rich=node as RichTextBox;
            if(field==null && rich==null)return null;
            string selected,before="",after="";
            Rect first=Rect.Empty,last=Rect.Empty;
            Visual surface;
            if(field!=null){
                if(field.SelectionLength==0)return null;
                Limit(field.SelectionLength);
                selected=field.SelectedText;
                int start=field.SelectionStart,end=start+field.SelectionLength;
                string text=field.Text;
                int from=Math.Max(0,start-SelectionCapture.MaxContext);
                before=text.Substring(from,start-from);
                after=text.Substring(end,Math.Min(SelectionCapture.MaxContext,text.Length-end));
                first=field.GetRectFromCharacterIndex(start);
                last=field.GetRectFromCharacterIndex(end-1,true);
                surface=field;
            }else{
                var selection=rich.Selection;
                if(selection.IsEmpty)return null;
                selected=selection.Text;
                Limit(selected.Length);
                var start=selection.Start;var end=selection.End;
                if(start.Paragraph!=null)before=new TextRange(start.Paragraph.ContentStart,start).Text;
                if(end.Paragraph!=null)after=new TextRange(end,end.Paragraph.ContentEnd).Text;
                first=start.GetCharacterRect(LogicalDirection.Forward);
                last=end.GetCharacterRect(LogicalDirection.Backward);
                var host=rich.Template.FindName("PART_ContentHost",rich) as ScrollViewer;
                surface=host!=null?(host.Content as Visual)??rich:rich;
            }
            if(String.IsNullOrWhiteSpace(selected))return null;
            var reading=new Reading {Selection=selected,Before="",After="",SourceWindow=hwnd,Anchor=cursor,UsageActivity="应用内划词"};
            if(!first.IsEmpty){
                var a=surface.PointToScreen(first.TopLeft);
                var b=surface.PointToScreen(first.BottomRight);
                var bounds=new Rect(window.PointToScreen(new Point()),window.PointToScreen(new Point(window.ActualWidth,window.ActualHeight)));
                if(bounds.Contains(b)){
                    reading.Anchor=new Drawing.Point((int)Math.Round(a.X),(int)Math.Round(b.Y));
                    if(!last.IsEmpty && Math.Abs(first.Top-last.Top)<1){
                        var c=surface.PointToScreen(last.BottomRight);
                        if(bounds.Contains(c))reading.SelectionBounds=Drawing.Rectangle.FromLTRB((int)Math.Floor(Math.Min(a.X,c.X)),
                            (int)Math.Floor(a.Y),(int)Math.Ceiling(Math.Max(a.X,c.X)),(int)Math.Ceiling(b.Y));
                    }
                }
            }
            if(selected.IndexOfAny(new[]{'\r','\n'})<0){
                int left=Math.Max(before.LastIndexOfAny(new[]{'\r','\n'})+1,before.Length-SelectionCapture.MaxContext);
                int right=after.IndexOfAny(new[]{'\r','\n'});
                reading.Before=before.Substring(left);
                reading.After=after.Substring(0,Math.Min(right<0?after.Length:right,SelectionCapture.MaxContext));
                if(expandWords)WordBoundaries.Complete(null,reading);
                SentenceContext.Trim(reading);
            }
            return reading;
        }
        static void Limit(int length)
        {
            if(length>SelectionCapture.MaxSelection)throw new ArgumentException("选区超过 4096 字符，请缩小选区。");
        }
        internal static void Notice(Window source,string message)
        {
            var tip=new ToolTip {Content=message,PlacementTarget=source,Placement=PlacementMode.MousePoint,IsOpen=true};
            var timer=new DispatcherTimer {Interval=TimeSpan.FromSeconds(2.5)};
            timer.Tick+=delegate {timer.Stop();tip.IsOpen=false;};timer.Start();
        }
    }
}
