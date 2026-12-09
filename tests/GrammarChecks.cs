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
        create = app.GetType("Pisces.GrammarInput",true).GetMethod("Create",Members);
        var analysis = app.GetType("Pisces.GrammarAnalysis",true);
        parse = analysis.GetMethod("Parse",Members);
        missingLetDetails = analysis.GetMethod("MissingLetDetails",Members);

        foreach(bool quoted in new[]{true,false})
        {
            string roles = quoted ? WrongQuoted : WrongIndexed;
            var result = Parse(LetSentence,"{\"s\":1,"+roles+","+Frame+"}",quoted);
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

    static void Check(string label,bool passed)
    {
        if(!passed)throw new InvalidOperationException(label);
        Console.WriteLine("PASS "+label);
    }
}
