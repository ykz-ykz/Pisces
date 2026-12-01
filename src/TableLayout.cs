using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Pisces
{
    internal static class TableLayout
    {
        static char Separator(string line)
        {
            if (line.Contains('\t') && line.Trim('\t',' ').Contains('\t')) return '\t';
            if (line.Trim().StartsWith("|") && line.TrimEnd().EndsWith("|") && line.Trim().Length > 2) return '|';
            return '\0';
        }
        static string[] Row(string line, char separator)
        {
            if (separator == '|') line = line.Trim().Trim('|');
            return line.Split(separator).Select(cell => cell.Trim()).ToArray();
        }
        public static void Populate(StackPanel page, string text, Func<string,FrameworkElement> paragraph)
        {
            string[] lines = Regex.Split(text, @"\r\n|\r|\n");
            int start = 0, i = 0;
            while (i < lines.Length)
            {
                char separator = Separator(lines[i]);
                if (separator == '\0') { i++; continue; }
                int end = i + 1;
                while (end < lines.Length && Separator(lines[end]) == separator) end++;
                if (end - i < 2) { i++; continue; }
                if (start < i) page.Children.Add(paragraph(String.Join("\n", lines, start, i-start)));
                var rows = lines.Skip(i).Take(end-i).Select(line => Row(line,separator)).ToList();
                page.Children.Add(Table(rows, separator == '|'));
                i = start = end;
            }
            if (start < lines.Length) page.Children.Add(paragraph(String.Join("\n", lines, start, lines.Length-start)));
        }
        static Grid Table(List<string[]> rows, bool markdown)
        {
            var grid = new Grid { Margin = new Thickness(0,3,0,6) };
            int count = rows.Max(row => row.Length);
            for (int c = 0; c < count; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1,GridUnitType.Star) });
            bool header = markdown && rows.Count >= 2 && rows[1].All(cell => Regex.IsMatch(cell, @"^:?-{3,}:?$"));
            if (header) rows.RemoveAt(1);
            for (int r = 0; r < rows.Count; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int c = 0; c < rows[r].Length; c++)
                {
                    var cell = new Border { Padding = new Thickness(7,6,7,6),
                        BorderThickness = new Thickness(0,0,0,1), BorderBrush = Brushes.Gainsboro,
                        Background = header && r == 0 ? Brushes.WhiteSmoke : Brushes.Transparent,
                        Child = new TextBlock { Text = rows[r][c], TextWrapping = TextWrapping.Wrap,
                            FontSize = 15, FontWeight = header && r == 0 ? FontWeights.SemiBold : FontWeights.Normal } };
                    Grid.SetRow(cell,r); Grid.SetColumn(cell,c); grid.Children.Add(cell);
                }
            }
            return grid;
        }
    }
}
