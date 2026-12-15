using System;
using System.Collections;
using System.Linq;
using System.Reflection;

static class GrammarChecks
{
    const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    const string LetSentence = "Let the example sentences and buttons flow with the content";
    const string Frame = "\"f\":[[\"Let\",\"the example sentences and buttons\",\"flow with the content\",[[\"V\",\"flow\"],[\"A\",\"with the content\"]]]]";
    const string WrongQuoted = "\"g\":[[\"V\",\"Let\"],[\"S\",\"the example sentences and buttons\"],[\"V\",\"flow\"],[\"C\",\"with the content\"]]";
    const string WrongIndexed = "\"g\":[[1,1,2],[2,6,1],[7,7,2],[8,10,4]]";
    static MethodInfo create, parse, missingLetDetails;

    [STAThread]
    static int Main(string[] args)
    {
        try { Run(args[0]); return 0; }
        catch(Exception error)
        {
            for(var cause=error;cause!=null;cause=cause.InnerException)
                Console.Error.WriteLine(cause.GetType().Name+": "+cause.Message);
            return 1;
        }
    }

    static void Run(string path)
    {
        var app = Assembly.LoadFrom(path);
        CheckFlashSnapshots(app);
        create = app.GetType("Pisces.GrammarInput",true).GetMethod("Create",Members);
        var analysis = app.GetType("Pisces.GrammarAnalysis",true);
        parse = analysis.GetMethod("Parse",Members);
        missingLetDetails = analysis.GetMethod("MissingLetDetails",Members);
        var budget=analysis.GetMethod("OutputBudget",Members);
        var api=app.GetType("Pisces.ModelApi",true).GetMethod("SetOutputBudget",Members);
        foreach(string model in new[]{"Gemini","DeepSeek","Doubao","Chat"})
        {
            bool google=model=="Gemini";
            var payload=new System.Collections.Generic.Dictionary<string,object>();
            var config=new System.Collections.Generic.Dictionary<string,object>{{"thinking_level","low"}};
            if(google)payload["generation_config"]=config;
            int limit=(int)budget.Invoke(null,new object[]{25,google,model=="DeepSeek"});
            api.Invoke(null,new object[]{payload,google,limit});
            Check(model+" has a bounded grammar budget and preserves thinking configuration",
                limit>0 && limit<=4096 && (google ? (int)config["max_output_tokens"]==limit &&
                (string)config["thinking_level"]=="low" : (int)payload["max_tokens"]==limit));
        }
        CheckBridgeContext(app);
        CheckTranslationCoverage(app);
        CheckDictionaryHeadword(app);

        foreach(bool quoted in new[]{true,false})
        {
            string roles = quoted ? WrongQuoted : WrongIndexed;
            var result = Parse(LetSentence,"{\"s\":1,"+roles+","+Frame+"}",quoted);
            if(quoted)
            {
                var cached=analysis.GetMethod("AsCached",Members).Invoke(result,null);
                Check("grammar cache reports zero additional usage without mutating the original",
                    !(bool)Field(result,"Reused") && ((string)analysis.GetMethod("Meter",Members)
                    .Invoke(cached,new object[]{true})).Contains("入 0 · 出 0"));
                var bubble=app.GetType("Pisces.TranslationBubble",true);
                var shared=bubble.GetMethod("AddGrammarRuns",Members);
                var span=Activator.CreateInstance(shared.GetParameters()[0].ParameterType);
                var ink=Delegate.CreateDelegate(shared.GetParameters()[3].ParameterType,
                    app.GetType("Pisces.LensWindow",true).GetMethod("WorkbenchGrammarInk",Members));
                var parameters=new object[]{span,Input(LetSentence),result,ink,null};
                var runs=(Array)shared.Invoke(null,parameters);
                var tip=runs.GetValue(6).GetType().GetProperty("ToolTip");
                Check("shared WPF renderer shows complement and internal adverbial",
                    tip.GetValue(runs.GetValue(6),null).ToString().Contains("核心动词") &&
                    tip.GetValue(runs.GetValue(7),null).ToString().Contains("内部状语"));
            }
            Check("validated frame repairs the displayed subject, object and complement",
                Ranges(result,"Groups")=="1-1:2,2-6:3,7-10:9");
            Check("core verb and adverbial stay inside the object complement",
                Ranges(result,"ComplementDetails")=="7-7:2,8-10:6");
            Check("imperative subject is implicit",(bool)Field(result,"ImplicitSubject"));
            Check("contradictory frame is rejected when no valid scope supports it",
                Rejected(LetSentence,"{\"s\":1,"+roles+"}",quoted));
        }
        var outerOnly = Parse(LetSentence,"{\"s\":1,\"g\":[[\"V\",\"Let\"],[\"O\",\"the example sentences and buttons\"]," +
            "[\"Q\",\"flow with the content\"]]}");
        Check("accurate outer colors alone trigger the scoped details retry",
            (bool)missingLetDetails.Invoke(null,new[]{Input(LetSentence),outerOnly}));
        const string Directional = "Let the tenant in through the back door.";
        var directional = Parse(Directional,"{\"s\":1,\"g\":[[\"V\",\"Let\"],[\"O\",\"the tenant\"]," +
            "[\"Q\",\"in through the back door\"]]}");
        Check("a directional complement does not trigger a nonfinite parse",
            !(bool)missingLetDetails.Invoke(null,new[]{Input(Directional),directional}));

        var nested = Parse("When the lamp went off, she called.",
            "{\"s\":1,\"g\":[[\"A\",\"When the lamp went off\"],[\"S\",\"she\"],[\"V\",\"called\"]]," +
            "\"c\":[[\"time\",\"When the lamp went off\",\"When\",[[\"S\",\"the lamp\"],[\"V\",\"went off\"]]]]}");
        Check("verified local clause roles override a broad adverbial color",
            Ranges(nested,"Groups").Contains("2-3:1,4-5:2"));
        Check("clause boundaries include the real linker",Ranges(nested,"Clauses")=="1-5:4");

        var rental = Parse("Let the flat at market rate.",
            "{\"s\":1,\"g\":[[\"V\",\"Let\"],[\"O\",\"the flat\"],[\"A\",\"at market rate\"]]}");
        Check("lexical let does not require a causative frame",Ranges(rental,"ComplementDetails")=="");

        var quote = Parse("If the display shows “ready”, press the button.",
            "{\"s\":1,\"g\":[[\"L\",\"If\"],[\"S\",\"the display\"],[\"V\",\"shows\"],[\"O\",\"\\\"ready\\\"\"],[\"V\",\"press\"],[\"O\",\"the button\"]]," +
            "\"c\":[[5,\"If the display shows \\\"ready\\\"\",\"If\"]]}");
        Check("curly quotes do not shift the clause or following verb",
            Ranges(quote,"Clauses")=="1-7:5" && Ranges(quote,"Groups").Contains("9-9:2"));

        var timePhrase = Parse("We had the windows cleaned before lunch.",
            "{\"s\":1,\"g\":[[\"S\",\"We\"],[\"V\",\"had\"],[\"O\",\"the windows\"],[\"Q\",\"cleaned\"],[\"A\",\"before lunch\"]]," +
            "\"c\":[[4,\"before lunch\",\"before\"]]}");
        Check("a time prepositional phrase does not create a clause",Ranges(timePhrase,"Clauses")=="");

        var timeClause = Parse("Call me before leaving.",
            "{\"s\":1,\"g\":[[\"V\",\"Call\"],[\"O\",\"me\"],[\"A\",\"before leaving\"]]," +
            "\"c\":[[4,\"before leaving\",\"before\",[[\"V\",\"leaving\"]]]]}");
        Check("a reduced time clause keeps its predication",Ranges(timeClause,"Clauses")=="3-4:4");

        var cloze=Parse("Leo tried to ____ until we arrived.",
            "{\"s\":1,\"g\":[[\"S\",\"Leo\"],[\"V\",\"tried\"],[\"C\",\"to ____\"],[\"L\",\"until\"],[\"S\",\"we\"],[\"V\",\"arrived\"]],"+
            "\"c\":[[\"time\",\"until we arrived\",\"until\"]],\"p\":[[\"try to ____\",\"试图做某事\"]]}");
        Check("a cloze slot keeps one range and leaves the later clause aligned",
            Ranges(cloze,"Groups").Contains("3-4:4,5-5:7,6-6:1,7-7:2") && Ranges(cloze,"Clauses")=="5-7:4");
        Check("cloze blanks are excluded from glossary entries", !((IEnumerable)Field(cloze,"Phrases")).Cast<object>().Any());

        var missingAfter = Parse("Call me after closing the shop.",
            "{\"s\":1,\"g\":[[\"V\",\"Call\"],[\"O\",\"me\"],[\"A\",\"after\"],[\"V\",\"closing\"],[\"O\",\"the shop\"]]," +
            "\"c\":[[\"nonfinite\",\"closing the shop\",\"\",[[\"V\",\"closing\"],[\"O\",\"the shop\"]]]]}");
        Check("an adjacent after is restored to its verified temporal clause",
            Ranges(missingAfter,"Clauses")=="3-6:4");

        var selected = Parse("We were made to wait outside.",
            "{\"s\":1,\"g\":[[\"S\",\"We\"],[\"V\",\"were made\"],[\"C\",\"to\"],[\"V\",\"wait\"],[\"A\",\"outside\"]]," +
            "\"c\":[[\"nonfinite\",\"to wait outside\",\"\",[[\"V\",\"wait\"],[\"A\",\"outside\"]]]]}");
        Check("selected nonfinite complement retains its full outer role",
            Ranges(selected,"Groups").Contains("4-6:4"));

        var purpose = Parse("Lena saved a copy in order to check it.",
            "{\"s\":1,\"g\":[[\"S\",\"Lena\"],[\"V\",\"saved\"],[\"O\",\"a copy\"],[\"L\",\"in order\"],[\"A\",\"to\"],[\"V\",\"check\"],[\"O\",\"it\"]]," +
            "\"c\":[[\"purpose\",\"order to check it\",\"order\",[[\"V\",\"check\"],[\"O\",\"it\"]]]]}");
        Check("in order to is recovered as one full linker",
            Ranges(purpose,"Clauses")=="5-9:8" &&
            (int)Field(((IEnumerable)Field(purpose,"Clauses")).Cast<object>().Single(),"ConnectorLast")==7);

        Check("an aligned reply cannot silently drop the beginning of a question",
            Rejected("Why did the lamp fail when it got cold?",
                "{\"s\":1,\"g\":[[\"S\",\"the lamp\"],[\"V\",\"fail\"],[\"L\",\"when\"],[\"S\",\"it\"],[\"V\",\"got\"],[\"P\",\"cold\"]]}",true));

        var whatDo = Parse("What would you do if the signal stopped?",
            "{\"s\":1,\"g\":[[\"Q\",\"What\"],[\"A\",\"would\"],[\"S\",\"you\"],[\"V\",\"do\"],[\"L\",\"if\"]," +
            "[\"S\",\"the signal\"],[\"V\",\"stopped\"]]}");
        Check("fronted what is the object of do, with inversion preserved",
            Ranges(whatDo,"Groups").StartsWith("1-1:3,2-2:2,3-3:1,4-4:2,"));

        var inverted = Parse("Could she stay here?",
            "{\"s\":1,\"g\":[[\"Q\",\"Could\"],[\"S\",\"she\"],[\"V\",\"stay\"],[\"A\",\"here\"]]}");
        Check("an inverted modal stays part of the predicate",Ranges(inverted,"Groups").StartsWith("1-1:2,2-2:1,"));

        var modal = Parse("The draft might be deleted.",
            "{\"s\":1,\"g\":[[\"S\",\"The draft\"],[\"A\",\"might\"],[\"V\",\"be deleted\"]]}");
        Check("a modal immediately before be belongs to its verb group",
            Ranges(modal,"Groups").Contains("3-5:2"));

        var relative = Parse("The technician who fixed it left early.",
            "{\"s\":1,\"g\":[[\"S\",\"The technician\"],[\"S\",\"who\"],[\"V\",\"fixed\"],[\"O\",\"it\"],[\"V\",\"left\"],[\"A\",\"early\"]]," +
            "\"c\":[[\"relative\",\"who fixed it\",\"\"]]}");
        Check("a confirmed relative clause recovers its leading relative pronoun",
            (int)Field(((IEnumerable)Field(relative,"Clauses")).Cast<object>().Single(),"ConnectorFirst")==3);

        var frontIf = Parse("If the bell rings, call me.",
            "{\"s\":1,\"g\":[[\"L\",\"If\"],[\"S\",\"the bell\"],[\"V\",\"rings\"],[\"V\",\"call\"],[\"O\",\"me\"]]," +
            "\"c\":[[4,\"If the bell rings\",\"If\"]]}");
        Check("fronted if-clauses are conditional",Ranges(frontIf,"Clauses")=="1-4:5");

        var embeddedIf = Parse("Ask if the gate is locked.",
            "{\"s\":1,\"g\":[[\"V\",\"Ask\"],[\"L\",\"if\"],[\"S\",\"the gate\"],[\"V\",\"is\"],[\"P\",\"locked\"]]," +
            "\"c\":[[2,\"if the gate is locked\",\"if\"]]}");
        Check("embedded yes/no if-clauses keep their different role",Ranges(embeddedIf,"Clauses")=="2-6:2");

        var suggestion = Parse("Let’s check the schedule.",
            "{\"s\":1,\"u\":1,\"g\":[[\"X\",\"Let’s\"],[\"V\",\"check\"],[\"O\",\"the schedule\"]]}");
        Check("a let’s suggestion never claims the omitted subject you",!(bool)Field(suggestion,"ImplicitSubject"));
    }

    static void CheckBridgeContext(Assembly app)
    {
        var readingType=app.GetType("Pisces.Reading",true);
        var sentenceType=app.GetType("Pisces.SentenceContext",true);
        var apply=sentenceType.GetMethod("TryApplyBridgeContext",Members);
        var trim=sentenceType.GetMethod("Trim",Members);
        var reading=Activator.CreateInstance(readingType,true);
        readingType.GetField("Selection",Members).SetValue(reading,"stores");
        readingType.GetField("Before",Members).SetValue(reading,"");
        readingType.GetField("After",Members).SetValue(reading,"");
        const string text="Commuting along the same street or eating the same lunch requires very little mental effort, " +
            "so the brain quietly hits 'fast-forward (快进)' and stores fewer fresh details.";
        Check("a context truncated before the selection cannot be treated as its prefix",
            !(bool)apply.Invoke(null,new object[]{reading,text.Substring(0,140),null}) &&
            (string)Field(reading,"Before")=="");
        Check("the full sentence reaches the bridge with its selection offset",
            (bool)apply.Invoke(null,new object[]{reading,text,text.IndexOf("stores",StringComparison.Ordinal)}));
        trim.Invoke(null,new[]{reading});
        string before=(string)Field(reading,"Before"),after=(string)Field(reading,"After");
        Check("clipping retains the text following the selected verb",
            before.EndsWith("and ",StringComparison.Ordinal) && after==" fewer fresh details.");
        var markedText=readingType.GetMethod("MarkedText",Members);
        string prompt=(string)markedText.Invoke(reading,null);
        Check("the translation request marks the selection and retains its suffix",
            prompt==before+"<t>stores</t>"+after);
        const string repeated="The stores opened, and it stores backup files.";
        Check("selection offsets disambiguate repeated words",
            (bool)apply.Invoke(null,new object[]{reading,repeated,repeated.LastIndexOf("stores",StringComparison.Ordinal)}) &&
            (string)markedText.Invoke(reading,null)=="The stores opened, and it <t>stores</t> backup files.");
        Check("legacy bridge clients can omit the offset",
            (bool)apply.Invoke(null,new object[]{reading,"It stores backups.",null}) &&
            (string)Field(reading,"After")==" backups.");
        var ceased=Activator.CreateInstance(readingType,true);
        readingType.GetField("Selection",Members).SetValue(ceased,"ceased");
        const string bilingual="Pausing ceased to be the default.这种错觉在流媒体平台上很常见。";
        apply.Invoke(null,new object[]{ceased,bilingual,bilingual.IndexOf("ceased",StringComparison.Ordinal)});
        trim.Invoke(null,new[]{ceased});
        Check("a period before a parallel translation ends the lookup context",
            (string)Field(ceased,"Before")=="Pausing " && (string)Field(ceased,"After")==" to be the default.");
        var layout=readingType.GetProperty("Layout",Members).GetValue(ceased,null);
        var retry=(string)layout.GetType().GetMethod("StructuredTranslationInput",Members)
            .Invoke(layout,new[]{Field(ceased,"Before"),Field(ceased,"After")});
        Check("a contextual retry isolates the selection from its surroundings",
            retry=="{\"selected\":[\"ceased\"],\"before\":\"Pausing \",\"after\":\" to be the default.\"}");
    }

    static void CheckTranslationCoverage(Assembly app)
    {
        var type=app.GetType("Pisces.Reading",true);
        var reading=Activator.CreateInstance(type,true);
        const string source="She adopted a stray dog mainly for 【company】 after moving to an unfamiliar city alone.";
        const string gloss="独自搬到一个陌生城市后，她领养了一只流浪狗，主要是为了作伴。";
        type.GetField("Selection",Members).SetValue(reading,source);
        type.GetField("Before",Members).SetValue(reading,"25 ");
        type.GetField("After",Members).SetValue(reading,gloss);
        var layout=type.GetProperty("Layout",Members).GetValue(reading,null);
        var prepare=layout.GetType().GetMethod("TranslationInput",Members);
        string marked=(string)prepare.Invoke(layout,new object[]{"25 ",gloss});
        string standalone=(string)prepare.Invoke(layout,new object[]{null,null});
        Check("question emphasis does not compete with the sent sentence span",
            marked=="25 <t>"+source.Replace("【","").Replace("】","")+"</t>"+gloss &&
            standalone.Contains("for company after") && (string)Field(reading,"Selection")==source);

        var translate=app.GetType("Pisces.Translation",true).GetMethod("Parse",Members);
        bool rejected=false;
        try { translate.Invoke(null,new[]{reading,"{\"direction\":\"en-zh\",\"cells\":[\"陪伴\"]}"}); }
        catch(TargetInvocationException error) { rejected=error.InnerException is InvalidOperationException; }
        Check("a short gloss cannot pass for the whole sentence",rejected);
        var full=translate.Invoke(null,new[]{reading,"{\"direction\":\"en-zh\",\"cells\":[\""+gloss+"\"]}"});
        Check("the full translation may agree with the parallel text",(string)full.GetType().GetProperty("Plain",Members).GetValue(full,null)==gloss);

        var shortReading=Activator.CreateInstance(type,true);
        type.GetField("Selection",Members).SetValue(shortReading,"company");
        var shortResult=translate.Invoke(null,new[]{shortReading,"{\"direction\":\"en-zh\",\"cells\":[\"陪伴\"]}"});
        Check("the same gloss remains valid for a genuine word selection",
            (string)shortResult.GetType().GetProperty("Plain",Members).GetValue(shortResult,null)=="陪伴");
    }

    static void CheckDictionaryHeadword(Assembly app)
    {
        var readingType=app.GetType("Pisces.Reading",true);
        var reading=Activator.CreateInstance(readingType,true);
        readingType.GetField("Selection",Members).SetValue(reading,"alleviate\u200c");
        var translation=app.GetType("Pisces.Translation",true).GetMethod("Single",Members)
            .Invoke(null,new[]{reading,"en-zh","减轻",null});
        readingType.GetField("Result",Members).SetValue(reading,translation);
        Check("an invisible edge character does not hide the dictionary arrow or IPA",
            (string)readingType.GetProperty("DictionaryWord",Members).GetValue(reading,null)=="alleviate" &&
            !String.IsNullOrEmpty((string)translation.GetType().GetProperty("ipa",Members).GetValue(translation,null)));

        var dictionary=app.GetType("Pisces.DictionaryEntry",true);
        var parseEntry=dictionary.GetMethod("Parse",Members);
        const string target="submarine's";
        const string ipa="/səbmɝˈinz/";
        foreach(string wrong in new[]{"@|minute\nadj.|微小的", "adj.|微小的"})
        {
            bool rejected=false;
            try { parseEntry.Invoke(null,new object[]{wrong,ipa,target,null}); }
            catch(TargetInvocationException error) { rejected=error.InnerException is InvalidOperationException; }
            Check("dictionary entry requires the selected headword",rejected);
        }
        var entry=parseEntry.Invoke(null,new object[]{"@|submarine’s\n"+ipa+"\nn.|潜艇的\n@1|minute",null,target,null});
        var sense=((IEnumerable)dictionary.GetProperty("senses",Members).GetValue(entry,null)).Cast<object>().Single();
        Check("dictionary entry accepts typographic apostrophes and preserves the requested gloss",
            (string)sense.GetType().GetProperty("meaning",Members).GetValue(sense,null)=="潜艇的");
        Check("unrequested pronunciation labels are ignored",((IDictionary)Field(entry,"ReadingLabels")).Count==0);
    }

    static object Parse(string sentence,string json,bool quoted=true)
    {
        return parse.Invoke(null,new[]{Input(sentence),json,quoted});
    }

    static object Input(string sentence) { return create.Invoke(null,new object[]{sentence,"en","zh"}); }

    static bool Rejected(string sentence,string json,bool quoted)
    {
        try { Parse(sentence,json,quoted); return false; }
        catch(TargetInvocationException error) { return error.InnerException is InvalidOperationException; }
    }

    static object Field(object target,string name) { return target.GetType().GetField(name,Members).GetValue(target); }

    static string Ranges(object result,string field)
    {
        return String.Join(",",((IEnumerable)Field(result,field)).Cast<object>()
            .Select(span=>Field(span,"First")+"-"+Field(span,"Last")+":"+Field(span,"Kind")));
    }

    static void CheckFlashSnapshots(Assembly app)
    {
        var type=app.GetType("Pisces.ApiProfile",true);
        var mode=app.GetType("Pisces.ThinkingMode",true);
        var profile=Activator.CreateInstance(type);
        type.GetProperty("BaseUrl").SetValue(profile,"https://dashscope.aliyuncs.com/compatible-mode/v1",null);
        const string id="deepseek-v4.1-flash";
        foreach(string model in new[]{id,id+"-1017",id+"-1214"})
        {
            type.GetProperty("Model").SetValue(profile,model,null);
            type.GetProperty("ThinkingByModel").SetValue(profile,
                new System.Collections.Generic.Dictionary<string,string>{{model,"low"}},null);
            var payload=new System.Collections.Generic.Dictionary<string,object>();
            var level=mode.GetMethod("TranslationOverride",Members).Invoke(null,new[]{profile});
            mode.GetMethod("Apply",Members).Invoke(null,new[]{profile,payload,level});
            Check(model+" translates without thinking and retains saved preferences",
                (string)level=="none" && !(bool)payload["enable_thinking"] && !payload.ContainsKey("reasoning_effort") &&
                (string)type.GetMethod("ModeFor").Invoke(profile,new[]{model})=="low");
        }
        type.GetProperty("BaseUrl").SetValue(profile,"https://api.deepseek.com",null);
        Check("other endpoints keep their own translation settings",
            mode.GetMethod("TranslationOverride",Members).Invoke(null,new[]{profile})==null);
        foreach(string suffix in new[]{"-latest","-1214-test","-12ab","-123"})
            Check("reject unrelated suffix "+suffix,!(bool)mode.GetMethod("IsV41Flash",Members).Invoke(null,new[]{id+suffix}));
    }

    static void Check(string label,bool passed)
    {
        if(!passed)throw new InvalidOperationException(label);
        Console.WriteLine("PASS "+label);
    }
}
