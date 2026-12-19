using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using HtmlAgilityPack;

namespace Pisces
{
    internal static class EmbeddedHtmlParser
    {
        internal static void EnsureLoaded() { }
        static EmbeddedHtmlParser()
        {
            using(var stream=typeof(ReleaseNotes).Assembly.GetManifestResourceStream("Pisces.HtmlParser"))
            using(var buffer=new MemoryStream()){
                stream.CopyTo(buffer);
                var parser=Assembly.Load(buffer.ToArray());
                AppDomain.CurrentDomain.AssemblyResolve+=delegate(object sender,ResolveEventArgs e){
                    return e.Name==parser.FullName?parser:null;
                };
            }
        }
    }
    internal static class ReleaseNotes
    {
        internal static FlowDocument Render(GitHubRelease release)
        {
            EmbeddedHtmlParser.EnsureLoaded();
            var doc=new FlowDocument {PagePadding=new Thickness(0),FontFamily=UiFonts.Text,
                FontSize=13,Foreground=BrushesForNotes.Text};
            if(String.IsNullOrWhiteSpace(release.body_html))
                doc.Blocks.Add(new Paragraph(new Run(String.IsNullOrWhiteSpace(release.body)?"此版本未附发布说明。":release.body)));
            else ReleaseHtml.Fill(doc,release);
            return doc;
        }
    }
    internal static class BrushesForNotes
    {
        internal static readonly Brush Text=new SolidColorBrush(Color.FromRgb(28,36,33));
        internal static readonly Brush Accent=new SolidColorBrush(Color.FromRgb(40,95,80));
        internal static readonly Brush Tint=new SolidColorBrush(Color.FromRgb(231,241,235));
    }
    // Only construct local WPF document elements. Release HTML never becomes executable UI or XAML.
    internal sealed class ReleaseHtml
    {
        readonly Uri page;
        ReleaseHtml(string url){page=new Uri(url);}
        internal static void Fill(FlowDocument doc,GitHubRelease release)
        {
            var html=new HtmlDocument();html.LoadHtml(release.body_html);
            new ReleaseHtml(release.Page).Blocks(doc.Blocks,html.DocumentNode.ChildNodes);
        }
        static Paragraph Para(){return new Paragraph {Margin=new Thickness(0,1,0,7),LineHeight=21};}
        static string Plain(HtmlNode n){return WebUtility.HtmlDecode(n.InnerText);}
        static bool Skip(HtmlNode n){return n.NodeType==HtmlNodeType.Comment || n.Name=="script" || n.Name=="style" || n.Name=="svg" ||
            n.Name=="iframe" || n.Name=="object" || n.Name=="video" || n.Name=="audio" || n.GetAttributeValue("aria-hidden","")=="true";}
        void Blocks(BlockCollection blocks,IEnumerable<HtmlNode> nodes)
        {
            Paragraph pending=null;
            foreach(var n in nodes){
                if(Skip(n))continue;
                string name=n.Name;
                if(name=="div" || name=="section" || name=="article" || name=="details"){
                    pending=null;Blocks(blocks,n.ChildNodes);continue;
                }
                if(name=="ul" || name=="ol"){
                    pending=null;var list=new List {MarkerStyle=name=="ol"?TextMarkerStyle.Decimal:TextMarkerStyle.Disc,
                        Margin=new Thickness(0,0,0,5),Padding=new Thickness(23,0,0,0)};
                    int start=n.GetAttributeValue("start",1);if(start>0)list.StartIndex=start;
                    foreach(var item in n.ChildNodes.Where(x=>x.Name=="li")){
                        var li=new ListItem();Blocks(li.Blocks,item.ChildNodes);list.ListItems.Add(li);
                    }
                    blocks.Add(list);continue;
                }
                if(name=="blockquote"){
                    pending=null;var quote=new Section {BorderBrush=BrushesForNotes.Accent,BorderThickness=new Thickness(2,0,0,0),
                        Padding=new Thickness(10,2,0,0),Margin=new Thickness(0,3,0,7)};
                    Blocks(quote.Blocks,n.ChildNodes);blocks.Add(quote);continue;
                }
                if(name=="table"){
                    pending=null;var table=new Table {CellSpacing=2,Margin=new Thickness(0,3,0,8)};
                    var group=new TableRowGroup();table.RowGroups.Add(group);
                    foreach(var tr in n.Descendants("tr")){
                        var row=new TableRow();group.Rows.Add(row);
                        foreach(var td in tr.ChildNodes.Where(x=>x.Name=="td" || x.Name=="th")){
                            var cp=Para();InlineChildren(cp.Inlines,td);
                            var cell=new TableCell(cp){Padding=new Thickness(4),Background=BrushesForNotes.Tint};
                            if(td.Name=="th")cell.FontWeight=FontWeights.SemiBold;row.Cells.Add(cell);
                        }
                    }
                    blocks.Add(table);continue;
                }
                if(name=="pre" || name=="p" || name=="summary" || Regex.IsMatch(name,"^h[1-6]$")){
                    pending=null;var para=Para();
                    if(name=="pre"){para.FontFamily=new FontFamily("Consolas");para.FontSize=12;para.Background=BrushesForNotes.Tint;para.Inlines.Add(Plain(n).TrimEnd());}
                    else {
                        if(name!="p"){para.FontSize=name=="h1"?19:name=="h2"?17:15;para.FontWeight=FontWeights.SemiBold;para.Margin=new Thickness(0,8,0,5);}
                        if(name=="h1" || name=="h2")para.FontFamily=UiFonts.Heading(Plain(n));
                        InlineChildren(para.Inlines,n);
                    }
                    blocks.Add(para);continue;
                }
                if(n.Name=="#text" && pending==null && String.IsNullOrWhiteSpace(Plain(n)))continue;
                if(pending==null){pending=Para();blocks.Add(pending);}
                InlineNode(pending.Inlines,n);
            }
        }
        void InlineChildren(InlineCollection dest,HtmlNode parent,bool inLink=false){foreach(var node in parent.ChildNodes)InlineNode(dest,node,inLink);}
        void InlineNode(InlineCollection dest,HtmlNode n,bool inLink=false)
        {
            if(Skip(n))return;
            if(n.Name=="#text"){dest.Add(new Run(Regex.Replace(Plain(n),@"\s+"," ")));return;}
            if(n.Name=="br"){dest.Add(new LineBreak());return;}
            if(n.Name=="img"){dest.Add(new Run(HtmlEntity.DeEntitize(n.GetAttributeValue("alt","图片"))));return;}
            if(n.Name=="input"){if(n.GetAttributeValue("type","")=="checkbox")dest.Add(n.Attributes["checked"]!=null?"☑ ":"☐ ");return;}
            Span span;
            bool nextInLink=inLink;
            switch(n.Name){
                case "strong":case "b":span=new Bold();break;
                case "i":case "em":span=new Italic();break;
                case "del":case "s":span=new Span {TextDecorations=TextDecorations.Strikethrough};break;
                case "code":span=new Span {FontFamily=new FontFamily("Consolas"),Background=BrushesForNotes.Tint};break;
                case "a":
                    if(inLink){InlineChildren(dest,n,true);return;}
                    Uri url;string href=HtmlEntity.DeEntitize(n.GetAttributeValue("href",""));
                    if(href.Length==0 || href.StartsWith("#") || !Uri.TryCreate(page,href,out url) || url.Scheme!="https" || url.UserInfo.Length!=0){InlineChildren(dest,n,inLink);return;}
                    var link=new Hyperlink {NavigateUri=url,Foreground=BrushesForNotes.Accent,ToolTip=url.AbsoluteUri};
                    link.RequestNavigate+=delegate(object sender,System.Windows.Navigation.RequestNavigateEventArgs e){e.Handled=true;OpenLink(e.Uri);};
                    span=link;nextInLink=true;break;
                default:InlineChildren(dest,n,inLink);return;
            }
            dest.Add(span);InlineChildren(span.Inlines,n,nextInLink);
        }
        internal static void OpenLink(Uri url)
        {
            if(url.Scheme!="https")return;
            try{Process.Start(new ProcessStartInfo(url.AbsoluteUri){UseShellExecute=true});}
            catch(System.ComponentModel.Win32Exception){MessageBox.Show(url.AbsoluteUri,"请在浏览器中打开");}
        }
    }
}
