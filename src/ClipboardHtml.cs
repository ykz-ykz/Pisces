using System;
using System.Text;
using HtmlAgilityPack;

namespace Pisces
{
    internal static class ClipboardHtml
    {
        // Walk text nodes only. Clipboard HTML is never displayed or loaded in a browser.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        internal static string PlainText(string html)
        {
            var doc=new HtmlDocument {OptionMaxNestedChildNodes=256};
            doc.LoadHtml(html);
            var text=new StringBuilder();
            Append(doc.DocumentNode,text);
            return text.ToString().Trim();
        }

        static void Append(HtmlNode node,StringBuilder text)
        {
            if(node.NodeType==HtmlNodeType.Text)
            {
                text.Append(HtmlEntity.DeEntitize(((HtmlTextNode)node).Text));
                return;
            }
            switch(node.Name)
            {
                case "script":case "style":case "head":case "template":case "noscript":return;
                case "br":text.AppendLine();return;
            }
            bool block=node.Name=="p" || node.Name=="div" || node.Name=="li" || node.Name=="tr" ||
                (node.Name.Length==2 && node.Name[0]=='h' && node.Name[1]>='1' && node.Name[1]<='6');
            if(block)LineBreak(text);
            foreach(var child in node.ChildNodes)Append(child,text);
            if(block)LineBreak(text);
            if(node.Name=="td" || node.Name=="th")text.Append('\t');
        }
        static void LineBreak(StringBuilder text)
        {
            if(text.Length>0 && text[text.Length-1]!='\n')text.AppendLine();
        }
    }
}
