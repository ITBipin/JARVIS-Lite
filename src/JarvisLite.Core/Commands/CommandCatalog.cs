namespace JarvisLite.Core.Commands;

/// <summary>
/// Strictly enumerated command identifiers for v1.
/// Sentinel values (Unknown, Blocked) are never executable and exist only for auditing and refusal.
/// </summary>
public enum CommandId
{
    Unknown = 0,
    Blocked = 1,
    OpenNotepad = 10,
    OpenCalculator = 11,
    OpenPaint = 12,
    OpenVsCode = 13,
    OpenVisualStudio = 14,
    CloseNotepad = 15,
    CloseCalculator = 16,
    ClosePaint = 17,
    CloseVsCode = 18,
    CloseVisualStudio = 19,
    GetTime = 20,
    GetDate = 21,
    StopListening = 30,
    Goodbye = 31
}

public sealed record CommandDefinition(
    CommandId Id,
    string DisplayPhrase,
    string Description,
    string Category,
    bool RequiresApplicationLaunch,
    string? ApplicationKey,
    IReadOnlyList<string> AcceptedPhrases);

public static class CommandCatalog
{
    private static readonly IReadOnlyList<CommandDefinition> Definitions =
    [
        new(
            CommandId.OpenNotepad,
            "Open Notepad / नोटपैड खोलो",
            "Launch Windows Notepad (validated System32 path).",
            "Applications",
            true,
            nameof(CommandId.OpenNotepad),
            [
                "open notepad", "open note pad", "open the notepad", "open the note pad",
                "launch notepad", "launch note pad", "start notepad", "start note pad",
                "notepad open", "note pad open", "notepad", "note pad",
                "notepad kholo", "notepad khol do", "notepad open karo", "notepad chalu karo",
                "नोटपैड खोलो", "नोट पैड खोलो", "नोटपैड खोल दो", "नोट पैड खोल दो",
                "नोटपैड ओपन करो", "नोट पैड ओपन करो", "ओपन नोटपैड", "ओपन नोट पैड",
                "नोटपैड चालू करो", "नोटपैड चलाओ", "नोटपैड", "नोट पैड"
            ]),
        new(
            CommandId.OpenCalculator,
            "Open Calculator / कैलकुलेटर खोलो",
            "Launch Windows Calculator (validated System32 path).",
            "Applications",
            true,
            nameof(CommandId.OpenCalculator),
            [
                "open calculator", "open the calculator", "launch calculator", "start calculator",
                "open calc", "calculator open", "calculator", "calc",
                "calculator kholo", "calculator khol do", "calculator open karo", "calculator chalu karo",
                "कैलकुलेटर खोलो", "कैलकु लेटर खोलो", "कैलकुलेटर खोल दो", "कैलकुलेटर ओपन करो",
                "ओपन कैलकुलेटर", "कैलकुलेटर चालू करो", "कैलकुलेटर चलाओ", "कैलकुलेटर",
                "कैलकु लेटर", "गणक खोलो", "हिसाब किताब खोलो", "हिसाब खोलो"
            ]),
        new(
            CommandId.OpenPaint,
            "Open Paint / पेंट खोलो",
            "Launch Microsoft Paint (validated Windows path or app alias).",
            "Applications",
            true,
            nameof(CommandId.OpenPaint),
            [
                "open paint", "open the paint", "launch paint", "start paint",
                "open ms paint", "open m s paint", "open microsoft paint",
                "paint open", "ms paint", "m s paint", "microsoft paint", "paint",
                "paint kholo", "paint khol do", "paint open karo", "paint chalu karo",
                "पेंट खोलो", "पेंट खोल दो", "पेंट ओपन करो", "ओपन पेंट",
                "एमएस पेंट खोलो", "एम एस पेंट खोलो", "एमएस पेंट", "एम एस पेंट",
                "पेंट चालू करो", "पेंट चलाओ", "पेंट"
            ]),
        new(
            CommandId.OpenVsCode,
            "Open Visual Studio Code / वीएस कोड खोलो",
            "Launch Visual Studio Code if installed at a validated path.",
            "Applications",
            true,
            nameof(CommandId.OpenVsCode),
            [
                "open visual studio code",
                "open the visual studio code",
                "launch visual studio code",
                "start visual studio code",
                "open vs code",
                "open v s code",
                "open the vs code",
                "open vscode",
                "open code",
                "vs code open",
                "v s code open",
                "visual studio code",
                "vs code",
                "v s code",
                "vscode",
                "vs code kholo",
                "vscode kholo",
                "visual studio code kholo",
                "code kholo",
                "वीएस कोड खोलो",
                "वी एस कोड खोलो",
                "ओपन वीएस कोड",
                "ओपन वी एस कोड",
                "विजुअल स्टूडियो कोड खोलो",
                "विज़ुअल स्टूडियो कोड खोलो",
                "विजुअल स्टूडियो कोड ओपन करो",
                "कोड खोलो",
                "वीएस कोड",
                "वी एस कोड"
            ]),
        new(
            CommandId.OpenVisualStudio,
            "Open Visual Studio / विजुअल स्टूडियो खोलो",
            "Launch Visual Studio IDE if installed at a validated path.",
            "Applications",
            true,
            nameof(CommandId.OpenVisualStudio),
            [
                "open visual studio", "open the visual studio", "launch visual studio",
                "start visual studio", "visual studio open", "visual studio",
                "visual studio kholo", "visual studio open karo",
                "विजुअल स्टूडियो खोलो", "विज़ुअल स्टूडियो खोलो",
                "विजुअल स्टूडियो ओपन करो", "ओपन विजुअल स्टूडियो",
                "विजुअल स्टूडियो", "विज़ुअल स्टूडियो"
            ]),
        new(
            CommandId.CloseNotepad,
            "Close Notepad / नोटपैड बंद करो",
            "Gracefully close Windows Notepad (current user session only).",
            "Applications",
            true,
            nameof(CommandId.OpenNotepad),
            [
                "close notepad", "close note pad", "close the notepad", "exit notepad", "quit notepad",
                "notepad close", "notepad band karo", "notepad band kar do", "close notepad please",
                "नोटपैड बंद करो", "नोट पैड बंद करो", "नोटपैड बंद कर दो", "नोट पैड बंद कर दो",
                "नोटपैड क्लोज करो", "नोटपैड क्लोज", "क्लोज नोटपैड", "नोटपैड बंद"
            ]),
        new(
            CommandId.CloseCalculator,
            "Close Calculator / कैलकुलेटर बंद करो",
            "Close Windows Calculator (current user session only).",
            "Applications",
            true,
            nameof(CommandId.OpenCalculator),
            [
                "close calculator", "close the calculator", "close calc", "exit calculator", "quit calculator",
                "calculator close", "calculator band karo", "calculator band kar do",
                "कैलकुलेटर बंद करो", "कैलकु लेटर बंद करो", "कैलकुलेटर बंद कर दो",
                "कैलकुलेटर क्लोज करो", "क्लोज कैलकुलेटर", "कैलकुलेटर बंद"
            ]),
        new(
            CommandId.ClosePaint,
            "Close Paint / पेंट बंद करो",
            "Gracefully close Microsoft Paint (current user session only).",
            "Applications",
            true,
            nameof(CommandId.OpenPaint),
            [
                "close paint", "close the paint", "close ms paint", "close m s paint", "close microsoft paint",
                "exit paint", "quit paint", "paint close", "paint band karo", "paint band kar do",
                "पेंट बंद करो", "पेंट बंद कर दो", "एमएस पेंट बंद करो", "एम एस पेंट बंद करो",
                "पेंट क्लोज करो", "क्लोज पेंट", "पेंट बंद"
            ]),
        new(
            CommandId.CloseVsCode,
            "Close Visual Studio Code / वीएस कोड बंद करो",
            "Gracefully close Visual Studio Code (prompts if unsaved).",
            "Applications",
            true,
            nameof(CommandId.OpenVsCode),
            [
                "close visual studio code", "close the visual studio code", "close vs code", "close v s code",
                "close the vs code", "close vscode", "close code", "exit visual studio code", "exit vs code",
                "vs code close", "vs code band karo", "vscode band karo", "code band karo",
                "वीएस कोड बंद करो", "वी एस कोड बंद करो", "वीएस कोड बंद कर दो",
                "विजुअल स्टूडियो कोड बंद करो", "विज़ुअल स्टूडियो कोड बंद करो",
                "कोड बंद करो", "वीएस कोड बंद", "वी एस कोड बंद", "क्लोज वीएस कोड"
            ]),
        new(
            CommandId.CloseVisualStudio,
            "Close Visual Studio / विजुअल स्टूडियो बंद करो",
            "Gracefully close Visual Studio IDE (prompts if unsaved).",
            "Applications",
            true,
            nameof(CommandId.OpenVisualStudio),
            [
                "close visual studio", "close the visual studio", "exit visual studio", "quit visual studio",
                "visual studio close", "visual studio band karo", "visual studio band kar do",
                "विजुअल स्टूडियो बंद करो", "विज़ुअल स्टूडियो बंद करो", "विजुअल स्टूडियो बंद कर दो",
                "विजुअल स्टूडियो बंद", "क्लोज विजुअल स्टूडियो"
            ]),
        new(
            CommandId.GetTime,
            "What time is it? / समय क्या हुआ है",
            "Speak the current local system time.",
            "Information",
            false,
            null,
            [
                "what time is it", "what is the time", "whats the time", "what time is it now",
                "what time now", "what time", "tell me the time", "tell me time",
                "current time", "show time", "time now", "time",
                "time kya hua hai", "time batao", "samay kya hua hai", "samay batao",
                "kitne baje hain", "kitna baja hai", "abhi kitna baja hai",
                "टाइम क्या हुआ है", "टाइम क्या हुआ", "समय क्या हुआ है", "समय क्या हुआ",
                "क्या टाइम हुआ है", "क्या टाइम हुआ", "क्या समय हुआ है", "क्या समय है",
                "कितने बजे हैं", "कितने बजे", "कितना बजा है", "कितना टाइम हुआ",
                "टाइम हुआ है", "टाइम बताओ", "समय बताओ", "अभी क्या टाइम हुआ है",
                "अभी क्या समय है", "अभी समय क्या है", "टाइम", "समय"
            ]),
        new(
            CommandId.GetDate,
            "What's today's date? / आज की तारीख क्या है",
            "Speak the current local system date.",
            "Information",
            false,
            null,
            [
                "whats todays date",
                "what is todays date",
                "what is today date",
                "whats today date",
                "what is the date",
                "whats the date",
                "whats the date today",
                "what is the date today",
                "what date is it",
                "what date is today",
                "what day is it",
                "tell me the date",
                "tell me todays date",
                "todays date",
                "today date",
                "current date",
                "date today",
                "date",
                "aaj ki tarikh",
                "aaj ki tarikh kya hai",
                "tarikh kya hai",
                "tarikh batao",
                "date batao",
                "aaj ki date kya hai",
                "aaj kaun sa din hai",
                "आज की तारीख क्या है",
                "आज क्या तारीख है",
                "तारीख क्या है",
                "आज की डेट क्या है",
                "आज क्या डेट है",
                "डेट क्या है",
                "तारीख बताओ",
                "डेट बताओ",
                "आज कौन सा दिन है",
                "आज की तारीख",
                "आज की तिथि",
                "तारीख"
            ]),
        new(
            CommandId.StopListening,
            "Stop listening / सुनना बंद करो",
            "Immediately stop microphone capture and return to standby.",
            "Control",
            false,
            null,
            [
                "stop listening", "stop listen", "pause listening", "mute microphone",
                "stop mic", "stop microphone", "stop bipin", "stop jarvis", "stop",
                "sunna band karo", "band karo", "ruk jao", "chup ho jao",
                "सुनना बंद करो", "सुनना बंद", "बंद करो", "बंद हो जाओ",
                "रुक जाओ", "चुप हो जाओ", "माइक बंद करो", "माइक बंद",
                "लिसनिंग बंद करो", "स्टॉप लिसनिंग", "स्टॉप"
            ]),
        new(
            CommandId.Goodbye,
            "Goodbye Bipin / अलविदा बिपिन",
            "Say goodbye and stop microphone listening.",
            "Control",
            false,
            null,
            [
                "goodbye bipin", "good bye bipin", "good bipin", "bye bipin", "bye bye bipin",
                "goodbye jarvis", "good bye jarvis", "good jarvis", "bye jarvis",
                "bye bye jarvis", "goodbye", "good bye", "bye", "go to sleep",
                "alvida bipin", "alvida jarvis", "alvida", "so jao",
                "गुडबाय बिपिन", "गुड बाय बिपिन", "अलविदा बिपिन", "बाय बिपिन",
                "गुडबाय जार्विस", "गुड बाय जार्विस", "अलविदा जार्विस",
                "बाय जार्विस", "बाय बाय", "अलविदा", "गुडबाय", "गुड बाय", "सो जाओ"
            ])
    ];

    private static readonly Dictionary<CommandId, CommandDefinition> ById =
        Definitions.ToDictionary(d => d.Id);

    private static readonly Dictionary<string, CommandId> PhraseLookup = BuildPhraseLookup();

    public static IReadOnlyList<CommandDefinition> AllAllowedCommands => Definitions;

    public static bool TryGetDefinition(CommandId id, out CommandDefinition definition)
    {
        if (id is CommandId.Unknown or CommandId.Blocked)
        {
            definition = null!;
            return false;
        }

        return ById.TryGetValue(id, out definition!);
    }

    public static bool IsAllowedCommandId(CommandId id) =>
        id is not CommandId.Unknown and not CommandId.Blocked && ById.ContainsKey(id);

    public static bool TryMatchNormalizedPhrase(string normalizedPhrase, out CommandId commandId) =>
        PhraseLookup.TryGetValue(normalizedPhrase, out commandId);

    public static IReadOnlyList<string> GetAllAcceptedPhrases() =>
        PhraseLookup.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();

    private static Dictionary<string, CommandId> BuildPhraseLookup()
    {
        var map = new Dictionary<string, CommandId>(StringComparer.OrdinalIgnoreCase);
        foreach (var def in Definitions)
        {
            foreach (var phrase in def.AcceptedPhrases)
            {
                map[phrase] = def.Id;
            }
        }

        return map;
    }
}
