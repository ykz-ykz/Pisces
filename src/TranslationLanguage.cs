using System;

namespace Pisces
{
    internal sealed class TranslationLanguage
    {
        public const string DefaultFirst="zh",DefaultSecond="en";
        public string Code { get; private set; }
        public string Name { get; private set; }

        TranslationLanguage(string code,string name) { Code=code;Name=name; }

        internal static readonly TranslationLanguage[] Options={
            new TranslationLanguage("zh","中文"),new TranslationLanguage("en","英语"),
            new TranslationLanguage("ja","日语"),new TranslationLanguage("ko","韩语"),
            new TranslationLanguage("fr","法语"),new TranslationLanguage("de","德语"),
            new TranslationLanguage("es","西班牙语"),new TranslationLanguage("it","意大利语"),
            new TranslationLanguage("pt","葡萄牙语"),new TranslationLanguage("ru","俄语"),
            new TranslationLanguage("ar","阿拉伯语"),new TranslationLanguage("hi","印地语"),
            new TranslationLanguage("id","印度尼西亚语"),new TranslationLanguage("ms","马来语"),
            new TranslationLanguage("vi","越南语"),new TranslationLanguage("th","泰语"),
            new TranslationLanguage("tr","土耳其语"),new TranslationLanguage("nl","荷兰语"),
            new TranslationLanguage("pl","波兰语"),new TranslationLanguage("sv","瑞典语"),
            new TranslationLanguage("da","丹麦语"),new TranslationLanguage("no","挪威语"),
            new TranslationLanguage("fi","芬兰语"),new TranslationLanguage("uk","乌克兰语"),
            new TranslationLanguage("el","希腊语"),new TranslationLanguage("he","希伯来语"),
            new TranslationLanguage("fa","波斯语"),new TranslationLanguage("bn","孟加拉语"),
            new TranslationLanguage("ta","泰米尔语"),new TranslationLanguage("ur","乌尔都语"),
            new TranslationLanguage("ro","罗马尼亚语"),new TranslationLanguage("cs","捷克语"),
            new TranslationLanguage("hu","匈牙利语")
        };

        internal static string Label(string code)
        {
            var language=Array.Find(Options,l=>l.Code==code);
            return language==null ? code : language.Name;
        }
        internal static bool Supports(string code) { return Array.Exists(Options,l=>l.Code==code); }
    }
}
