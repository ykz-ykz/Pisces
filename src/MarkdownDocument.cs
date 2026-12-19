using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Pisces
{
    // Renders LLM Markdown replies into a selectable, theme-matched WPF FlowDocument.
    internal static class MarkdownDocument
    {
        static readonly Regex HeadingLine = new Regex(@"^(#{1,4})\s+(.+?)\s*#*\s*$", RegexOptions.Compiled);
        static readonly Regex BulletLine = new Regex(@"^\s*[-*•]\s+(.+)$", RegexOptions.Compiled);
        static readonly Regex OrderedLine = new Regex(@"^\s*(\d+)[.)]\s+(.+)$", RegexOptions.Compiled);
        static readonly Regex InlineToken = new Regex(@"(`[^`\r\n]+`|\*\*\*[^*\r\n]+?\*\*\*|\*\*[^*\r\n]+?\*\*|__[^_\r\n]+?__|~~[^~\r\n]+?~~|\*[^*\r\n]+?\*)", RegexOptions.Compiled);

        static bool IsRuleLine(string s)
        {
            char mark = '\0';
            int count = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (Char.IsWhiteSpace(c)) continue;
                if (c != '-' && c != '*' && c != '_') return false;
                if (mark == '\0') mark = c;
                else if (c != mark) return false;
                count++;
            }
            return count >= 3;
        }

        static readonly FontFamily MonoFont = new FontFamily("Cascadia Mono, Consolas, Courier New");
        static readonly Brush QuoteBorder = Freeze(Color.FromRgb(106, 151, 136));
        static readonly Brush QuoteBg = Freeze(Color.FromRgb(241, 247, 243));
        static readonly Brush CodeBg = Freeze(Color.FromRgb(0xEF, 0xEB, 0xF8));
        static readonly Brush CodeInk = Freeze(Color.FromRgb(0x48, 0x37, 0x71));
        static readonly Brush CodeBlockBg = Freeze(Color.FromRgb(241, 247, 243));
        static readonly Brush CodeBlockBorder = Freeze(Color.FromRgb(215, 230, 221));
        static readonly Brush HeadingInk = Freeze(Color.FromRgb(33, 59, 49));

        static SolidColorBrush Freeze(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        internal static RichTextBox CreateViewer(string markdown, Brush ink, Brush muted, Brush line)
        {
            var doc = Build(markdown ?? "", ink, muted, line);
            return new RichTextBox(doc)
            {
                IsReadOnly = true,
                IsReadOnlyCaretVisible = false,
                FontSize = 14.5,
                Foreground = ink,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(0, 2, 0, 2)
            };
        }

        internal static FlowDocument Build(string markdown, Brush ink, Brush muted, Brush line)
        {
            var doc = new FlowDocument
            {
                FontFamily = UiFonts.Text,
                PagePadding = new Thickness(0),
                FontSize = 14.5,
                Foreground = ink,
                TextAlignment = TextAlignment.Left
            };
            string[] lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int i = 0;
            while (i < lines.Length)
            {
                string raw = lines[i];
                string trimmed = raw.Trim();
                if (trimmed.Length == 0) { i++; continue; }

                // Fenced code block
                if (trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    var code = new StringBuilder();
                    i++;
                    while (i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                    {
                        if (code.Length > 0) code.Append('\n');
                        code.Append(lines[i]);
                        i++;
                    }
                    if (i < lines.Length) i++;
                    var block = new Paragraph(new Run(code.ToString()))
                    {
                        FontFamily = MonoFont,
                        FontSize = 13,
                        LineHeight = 20,
                        Foreground = ink,
                        Background = SystemParameters.HighContrast ? Brushes.Transparent : CodeBlockBg,
                        BorderBrush = SystemParameters.HighContrast ? line : CodeBlockBorder,
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(11, 8, 11, 8),
                        Margin = new Thickness(0, 6, 0, 10)
                    };
                    doc.Blocks.Add(block);
                    continue;
                }

                // Horizontal rule
                if (IsRuleLine(trimmed))
                {
                    var hr = new Border { BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = line, Margin = new Thickness(0, 10, 0, 10) };
                    doc.Blocks.Add(new BlockUIContainer(hr) { Margin = new Thickness(0) });
                    i++;
                    continue;
                }

                // Heading
                var heading = HeadingLine.Match(trimmed);
                if (heading.Success)
                {
                    int level = heading.Groups[1].Length;
                    var p = new Paragraph
                    {
                        FontFamily = level==1?UiFonts.Heading(heading.Groups[2].Value):UiFonts.Text,
                        FontSize = level == 1 ? 17.5 : level == 2 ? 16 : 15,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = SystemParameters.HighContrast ? ink : HeadingInk,
                        LineHeight = level == 1 ? 26 : 24,
                        Margin = new Thickness(0, doc.Blocks.Count == 0 ? 0 : (level <= 2 ? 14 : 11), 0, 6)
                    };
                    AddInlines(p.Inlines, heading.Groups[2].Value, ink);
                    doc.Blocks.Add(p);
                    i++;
                    continue;
                }

                // Blockquote
                if (trimmed.StartsWith(">", StringComparison.Ordinal))
                {
                    var quote = new Section
                    {
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        BorderBrush = SystemParameters.HighContrast ? ink : QuoteBorder,
                        Background = SystemParameters.HighContrast ? Brushes.Transparent : QuoteBg,
                        Padding = new Thickness(12, 8, 12, 8),
                        Margin = new Thickness(0, 6, 0, 10)
                    };
                    var quoteLines = new List<string>();
                    while (i < lines.Length && lines[i].TrimStart().StartsWith(">", StringComparison.Ordinal))
                    {
                        string content = lines[i].TrimStart().Substring(1);
                        if (content.StartsWith(" ", StringComparison.Ordinal)) content = content.Substring(1);
                        quoteLines.Add(content.Trim());
                        i++;
                    }
                    Paragraph qp = null;
                    foreach (string ql in quoteLines)
                    {
                        if (ql.Length == 0) { qp = null; continue; }
                        if (qp == null)
                        {
                            qp = new Paragraph { LineHeight = 23, Margin = new Thickness(0, 0, 0, 4), Foreground = ink };
                            quote.Blocks.Add(qp);
                        }
                        else qp.Inlines.Add(new LineBreak());
                        AddInlines(qp.Inlines, ql, ink);
                    }
                    if (quote.Blocks.LastBlock != null) quote.Blocks.LastBlock.Margin = new Thickness(0);
                    doc.Blocks.Add(quote);
                    continue;
                }

                // Unordered list
                if (BulletLine.IsMatch(raw))
                {
                    var list = new List
                    {
                        MarkerStyle = TextMarkerStyle.Disc,
                        MarkerOffset = 6,
                        Padding = new Thickness(20, 0, 0, 0),
                        Margin = new Thickness(0, 3, 0, 10)
                    };
                    while (i < lines.Length)
                    {
                        var m = BulletLine.Match(lines[i]);
                        if (!m.Success) break;
                        var p = new Paragraph { LineHeight = 25, Margin = new Thickness(0, 0, 0, 4) };
                        AddInlines(p.Inlines, m.Groups[1].Value.Trim(), ink);
                        list.ListItems.Add(new ListItem(p));
                        i++;
                    }
                    if (list.ListItems.LastListItem != null && list.ListItems.LastListItem.Blocks.LastBlock != null)
                        list.ListItems.LastListItem.Blocks.LastBlock.Margin = new Thickness(0);
                    doc.Blocks.Add(list);
                    continue;
                }

                // Ordered list
                if (OrderedLine.IsMatch(raw))
                {
                    var first = OrderedLine.Match(raw);
                    int startIndex;
                    if (!int.TryParse(first.Groups[1].Value, out startIndex) || startIndex < 1) startIndex = 1;
                    var list = new List
                    {
                        MarkerStyle = TextMarkerStyle.Decimal,
                        StartIndex = startIndex,
                        MarkerOffset = 6,
                        Padding = new Thickness(22, 0, 0, 0),
                        Margin = new Thickness(0, 3, 0, 10)
                    };
                    while (i < lines.Length)
                    {
                        var m = OrderedLine.Match(lines[i]);
                        if (!m.Success) break;
                        var p = new Paragraph { LineHeight = 25, Margin = new Thickness(0, 0, 0, 4) };
                        AddInlines(p.Inlines, m.Groups[2].Value.Trim(), ink);
                        list.ListItems.Add(new ListItem(p));
                        i++;
                    }
                    if (list.ListItems.LastListItem != null && list.ListItems.LastListItem.Blocks.LastBlock != null)
                        list.ListItems.LastListItem.Blocks.LastBlock.Margin = new Thickness(0);
                    doc.Blocks.Add(list);
                    continue;
                }

                // Regular paragraph (merge consecutive plain lines)
                var para = new Paragraph
                {
                    LineHeight = 25,
                    Margin = new Thickness(0, 0, 0, 9)
                };
                bool firstLine = true;
                while (i < lines.Length)
                {
                    string cur = lines[i];
                    string curTrim = cur.Trim();
                    if (curTrim.Length == 0 || curTrim.StartsWith("```", StringComparison.Ordinal) ||
                        curTrim.StartsWith(">", StringComparison.Ordinal) || HeadingLine.IsMatch(curTrim) ||
                        IsRuleLine(curTrim) || BulletLine.IsMatch(cur) || OrderedLine.IsMatch(cur))
                        break;
                    if (!firstLine) para.Inlines.Add(new LineBreak());
                    AddInlines(para.Inlines, curTrim, ink);
                    firstLine = false;
                    i++;
                }
                doc.Blocks.Add(para);
            }

            if (doc.Blocks.LastBlock != null)
            {
                var last = doc.Blocks.LastBlock;
                last.Margin = new Thickness(last.Margin.Left, last.Margin.Top, last.Margin.Right, 0);
            }
            return doc;
        }

        static int InlineDelimiterLength(string token)
        {
            if (token.StartsWith("***", StringComparison.Ordinal)) return 3;
            if (token.StartsWith("**", StringComparison.Ordinal) || token.StartsWith("__", StringComparison.Ordinal) ||
                token.StartsWith("~~", StringComparison.Ordinal)) return 2;
            return 1;
        }

        internal static string InlineText(string text)
        {
            return InlineToken.Replace(text ?? "", match => {
                int delimiter = InlineDelimiterLength(match.Value);
                return match.Value.Substring(delimiter, match.Length - delimiter * 2);
            });
        }

        internal static void AddInlines(InlineCollection target, string text, Brush ink, Action<InlineCollection,string> addText = null)
        {
            if (String.IsNullOrEmpty(text)) return;
            Action<InlineCollection,string> append = addText ?? ((inlines, value) => inlines.Add(new Run(value)));
            int pos = 0;
            foreach (Match m in InlineToken.Matches(text))
            {
                if (m.Index > pos)
                    append(target, text.Substring(pos, m.Index - pos));
                string tok = m.Value;
                int delimiter = InlineDelimiterLength(tok);
                string value = tok.Substring(delimiter, tok.Length - delimiter * 2);
                Span span;
                if (tok[0] == '`')
                {
                    span = new Span
                    {
                        FontFamily = MonoFont,
                        FontSize = 13.5,
                        Foreground = SystemParameters.HighContrast ? ink : CodeInk,
                        Background = SystemParameters.HighContrast ? Brushes.Transparent : CodeBg
                    };
                    if (addText == null) value = " " + value + " ";
                }
                else if (tok[0] == '~')
                {
                    span = new Span { TextDecorations = TextDecorations.Strikethrough };
                }
                else if (delimiter >= 2)
                {
                    span = new Bold { FontWeight = FontWeights.SemiBold };
                    if (delimiter == 3) span.FontStyle = FontStyles.Italic;
                }
                else span = new Italic();
                if (tok[0] == '`') append(span.Inlines, value);
                else AddInlines(span.Inlines, value, ink, addText);
                target.Add(span);
                pos = m.Index + m.Length;
            }
            if (pos < text.Length)
                append(target, text.Substring(pos));
        }
    }
}
