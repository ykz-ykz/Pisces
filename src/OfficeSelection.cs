using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.CSharp.RuntimeBinder;

namespace Pisces
{
    internal static class OfficeSelection
    {
        static readonly char[] ParagraphBreaks={'\r','\n','\a','\u2028','\u2029'};
        [DllImport("oleacc.dll")]
        static extern int AccessibleObjectFromWindow(IntPtr window,uint objectId,ref Guid iid,
            [MarshalAs(UnmanagedType.IDispatch)] out object model);

        // Bind to the focused document pane, never the globally active COM instance.
        internal static bool TryRead(IntPtr window,Point cursor,bool expandWords,CancellationToken token,out Reading result)
        {
            result=null;
            if(token.IsCancellationRequested)return true;
            var view=CopySelection.FocusIn(window);
            if(view==IntPtr.Zero)return false;
            string pane=CopySelection.ClassName(view);
            if(pane!="_WwG" && pane!="EXCEL7" && pane!="paneClassDC" && pane!="mdiClass")return false;

            object model=null,selection=null,range=null;
            try
            {
                var dispatch=new Guid("00020400-0000-0000-C000-000000000046");
                const uint nativeObjectModel=0xfffffff0;
                if(AccessibleObjectFromWindow(view,nativeObjectModel,ref dispatch,out model)!=0 || model==null)return false;
                selection=((dynamic)model).Selection;
                if(selection==null)return false;
                if(pane!="_WwG")
                {
                    string plain;
                    if(pane=="EXCEL7")
                    {
                        // Text is the displayed value, including date/number formatting.
                        // Let the app serialize multi-cell selections as tab-separated text.
                        if(Convert.ToDouble(((dynamic)selection).CountLarge)!=1)return false;
                        plain=((dynamic)selection).Text;
                    }
                    else
                    {
                        const int textSelection=3;
                        if((int)((dynamic)selection).Type!=textSelection)return false;
                        range=((dynamic)selection).TextRange;
                        if((int)((dynamic)range).Length==0)return true;
                        plain=((dynamic)range).Text;
                    }
                    if(String.IsNullOrWhiteSpace(plain))return true;
                    if(plain.Length>SelectionCapture.MaxSelection)throw new ArgumentException("选区超过 4096 字符，请缩小选区。");
                    if(!token.IsCancellationRequested && CopySelection.FocusIn(window)==view)
                        result=new Reading {Selection=plain,Before="",After="",Anchor=cursor,SourceWindow=window};
                    return true;
                }
                range=((dynamic)selection).Range;
                dynamic selected=range;
                int start=selected.Start,end=selected.End;
                if(start==end)return true;
                if(end-start>SelectionCapture.MaxSelection)throw new ArgumentException("选区超过 4096 字符，请缩小选区。");
                string value=selected.Text;
                if(String.IsNullOrWhiteSpace(value))return true;
                if(value.Length>SelectionCapture.MaxSelection)throw new ArgumentException("选区超过 4096 字符，请缩小选区。");
                var reading=new Reading {Selection=value,Before="",After="",Anchor=cursor,SourceWindow=window};
                if(value.IndexOfAny(ParagraphBreaks)<0)
                {
                    reading.Before=Neighbor(range,true);
                    reading.After=Neighbor(range,false);
                    if(expandWords)WordBoundaries.Complete(null,reading);
                    SentenceContext.Trim(reading);
                }
                if(!token.IsCancellationRequested && CopySelection.FocusIn(window)==view)result=reading;
                return true;
            }
            catch(COMException){return false;}
            catch(RuntimeBinderException){return false;}
            finally {Release(range);Release(selection);Release(model);}
        }

        static string Neighbor(object range,bool before)
        {
            object duplicate=null;
            try
            {
                duplicate=((dynamic)range).Duplicate;
                dynamic edge=duplicate;
                // Collapse and move only a duplicate, within the same document story.
                edge.Collapse(before ? 1 : 0);
                if(before)edge.MoveStart(1,-SelectionCapture.MaxContext/2);
                else edge.MoveEnd(1,SelectionCapture.MaxContext/2);
                string text=edge.Text ?? "";
                int boundary=before ? text.LastIndexOfAny(ParagraphBreaks) : text.IndexOfAny(ParagraphBreaks);
                return boundary<0 ? text : before ? text.Substring(boundary+1) : text.Substring(0,boundary);
            }
            catch(COMException){return "";}
            catch(RuntimeBinderException){return "";}
            finally {Release(duplicate);}
        }

        static void Release(object value)
        {
            if(value!=null && Marshal.IsComObject(value))Marshal.ReleaseComObject(value);
        }
    }
}
