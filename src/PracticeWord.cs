using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Pisces
{
    // One baseline-aligned inline keeps the note attached to its word at a line break.
    internal sealed class PracticeWord : StackPanel
    {
        internal readonly string Spelling;
        internal readonly InlineUIContainer Slot;

        internal PracticeWord(PronunciationPractice.WordNote note,string sentence,int start,TextBlock label,
            Brush red,Brush amber,Brush secondary,double width)
        {
            Spelling=sentence.Substring(start,note.text.Length);
            // The first measurement happens before this inline joins its text tree.
            TextOptions.SetTextFormattingMode(this,TextOptions.GetTextFormattingMode(label));
            MaxWidth=width;
            int end=start+Spelling.Length;
            // Keep trailing punctuation against the spelling even when the IPA is wider.
            var align=end<sentence.Length && ".,!?;:…)]}”’".IndexOf(sentence[end])>=0 ? TextAlignment.Right : TextAlignment.Left;
            var word=new TextBlock { Text=Spelling,FontFamily=label.FontFamily,FontSize=label.FontSize,
                FontWeight=label.FontWeight,Foreground=label.Foreground,TextWrapping=TextWrapping.Wrap,TextAlignment=align };
            Children.Add(word);
            word.Measure(new Size(width,double.PositiveInfinity));
            TextBlock.SetBaselineOffset(this,word.BaselineOffset);
            var hint=new TextBlock { FontSize=12,FontFamily=note.omitted ? UiFonts.Text : UiFonts.Phonetic,
                FontWeight=FontWeights.Normal,Foreground=secondary,TextWrapping=TextWrapping.Wrap,TextAlignment=align,
                Margin=new Thickness(0,0,0,2) };
            if(note.omitted)
                hint.Inlines.Add(new Run("漏读"){Foreground=red});
            else
                hint.Inlines.Add(Transcription(new[]{note},red,amber));
            Children.Add(hint);
            Slot=new InlineUIContainer(this){BaselineAlignment=BaselineAlignment.Baseline};
        }

        internal static Span Transcription(PronunciationPractice.WordNote[] words,Brush red,Brush amber)
        {
            var ipa=new Span(new Run("/")){FontFamily=UiFonts.Phonetic};
            for(int i=0;i<words.Length;i++)
            {
                if(i>0)ipa.Inlines.Add(new Run(" "));
                bool single=Pronunciation.OneSyllable(String.Concat(words[i].phones.Select(p=>p.ipa)));
                foreach(var phone in words[i].phones)
                {
                    if(!single && !String.IsNullOrEmpty(phone.stress))ipa.Inlines.Add(new Run(phone.stress));
                    var sound=new Run(Pronunciation.DisplaySound(phone.ipa,single));
                    if(phone.level>0)
                    {
                        sound.Foreground=phone.level>=2 ? red : amber;
                        sound.TextDecorations=TextDecorations.Underline;
                        if(SystemParameters.HighContrast && phone.level>=2)sound.FontWeight=FontWeights.Bold;
                    }
                    ipa.Inlines.Add(sound);
                }
            }
            ipa.Inlines.Add(new Run("/"));
            return ipa;
        }
    }
}
