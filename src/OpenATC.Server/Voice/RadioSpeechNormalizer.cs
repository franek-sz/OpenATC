using System.Globalization;
using System.Text.RegularExpressions;
using OpenATC.Server.Services;

namespace OpenATC.Server.Voice;

/// <summary>Rewrites a written transmission the way a controller says it, so the voice never has to read a number or code itself.</summary>
public static partial class RadioSpeechNormalizer
{
    private static readonly string[] Digits = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "niner"];

    private static readonly string[] Letters =
    [
        "Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel", "India", "Juliett", "Kilo", "Lima", "Mike",
        "November", "Oscar", "Papa", "Quebec", "Romeo", "Sierra", "Tango", "Uniform", "Victor", "Whiskey", "X-ray", "Yankee", "Zulu",
    ];

    /// <summary>Capitals that are neither spelled phonetically nor read as an ordinary word.</summary>
    private static readonly Dictionary<string, string> Abbreviations = new()
    {
        ["ILS"] = "I L S", ["QNH"] = "Q N H", ["QFE"] = "Q F E", ["IFR"] = "I F R", ["VFR"] = "V F R", ["VOR"] = "V O R",
        ["DME"] = "D M E", ["NDB"] = "N D B", ["RNP"] = "R N P", ["RNAV"] = "R nav", ["GPS"] = "G P S", ["RVR"] = "R V R",
        ["ATC"] = "A T C", ["UTC"] = "U T C", ["TCAS"] = "tee cass", ["ATIS"] = "ay tis", ["CTOT"] = "C T O T",
        ["LOC"] = "localizer", ["RWY"] = "runway", ["TWY"] = "taxiway", ["HDG"] = "heading", ["ALT"] = "altitude",
        ["OK"] = "okay", ["LOT"] = "Lot", ["KLM"] = "K L M", ["TNT"] = "T N T", ["UPS"] = "U P S",
    };

    /// <summary>Spoken names for callsigns filed with the airline's three-letter code, as SimBrief does.</summary>
    private static readonly Dictionary<string, string> Airlines = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LOT"] = "Lot", ["DLH"] = "Lufthansa", ["BAW"] = "Speedbird", ["AFR"] = "Air France", ["KLM"] = "K L M", ["SAS"] = "Scandinavian",
        ["RYR"] = "Ryanair", ["EZY"] = "Easy", ["WZZ"] = "Wizz Air", ["AUA"] = "Austrian", ["SWR"] = "Swiss", ["IBE"] = "Iberia",
        ["FIN"] = "Finnair", ["UAE"] = "Emirates", ["QTR"] = "Qatari", ["ETD"] = "Etihad", ["THY"] = "Turkish", ["SIA"] = "Singapore",
        ["QFA"] = "Qantas", ["AAL"] = "American", ["DAL"] = "Delta", ["UAL"] = "United", ["SWA"] = "Southwest", ["JBU"] = "JetBlue",
        ["ACA"] = "Air Canada", ["VIR"] = "Virgin", ["EIN"] = "Shamrock", ["TAP"] = "Air Portugal", ["EWG"] = "Eurowings",
        ["FDX"] = "FedEx", ["ENT"] = "Enter",
    };

    /// <summary>Four capitals are an airport code to be spelled, except when the model is only being emphatic.</summary>
    private static readonly HashSet<string> PlainWords = ["HOLD", "STOP", "TAXI", "LINE", "WAIT", "TURN", "LEFT", "ONLY", "LAND", "VIA", "AND", "THE", "NOT", "FOR", "STAR", "SID"];

    /// <summary>"LOT 123" and "LOT123" are both flown by "Lot", and "Speedbird 9" by "Speedbird". Empty for a registration.</summary>
    public static string AirlineOf(string callsign)
    {
        var name = new string([.. callsign.TakeWhile(c => char.IsLetter(c) || c == ' ')]).Trim();
        return Airlines.GetValueOrDefault(name) ?? (callsign.Any(char.IsDigit) && name.Length > 2 ? name : "");
    }

    public static string Normalize(string text, PhraseologyStyle style, string? callsign = null)
    {
        var point = style == PhraseologyStyle.FAA ? " point " : " decimal ";

        text = Markup().Replace(text, "").Replace('’', '\'').Replace('–', '-').Replace('—', ',');
        text = SlashWind().Replace(text, "$1 at $2");
        text = text.Replace("°", " degrees ").Replace("&", " and ");
        text = Unit().Replace(text, m => m.Groups[1].Value + " " + m.Groups[2].Value.ToUpperInvariant() switch
        {
            "KT" or "KTS" => "knots", "FT" => "feet", "NM" => "miles", "HPA" => "hectopascals", _ => "",
        });

        // First, so that its digits are never mistaken for a level or a runway.
        if (CallsignPattern(callsign) is { } pattern) text = Regex.Replace(text, pattern, SpeakCallsign(callsign!), RegexOptions.IgnoreCase);

        text = Frequency().Replace(text, m => Spell(m.Groups[1].Value) + point + Spell(Trim(m.Groups[2].Value)));
        text = AltimeterSetting().Replace(text, m => Spell(m.Value));
        text = FlightLevel().Replace(text, m => "flight level " + Spell(m.Groups[1].Value));
        text = Quantity().Replace(text, m => Thousands(m.Value));
        text = Decimal().Replace(text, m => Spell(m.Groups[1].Value) + point + Spell(m.Groups[2].Value));
        text = Clock().Replace(text, m => int.Parse(m.Value, CultureInfo.InvariantCulture) switch { 10 => "ten", 11 => "eleven", _ => "twelve" });
        text = Airbus().Replace(text, m => "A three " + AirbusNumber(m.Groups[1].Value) + " ");
        text = Boeing().Replace(text, m => "Boeing " + Spell(m.Groups[1].Value));
        text = Runway().Replace(text, m => Spell(m.Groups[1].Value) + m.Groups[2].Value switch { "L" => " left", "R" => " right", _ => " center" });

        text = Minus().Replace(text, "minus ");
        text = Separator().Replace(text, " ");
        text = CodeWithDigits().Replace(text, m => SpeakCode(m.Value));
        text = Number().Replace(text, m => " " + Spell(m.Value) + " ");
        text = Capitals().Replace(text, m => SpeakCapitals(m, text));

        text = SpaceBeforePunctuation().Replace(text, "$1");
        return Whitespace().Replace(text, " ").Trim();
    }

    private static string Spell(string code) => string.Join(' ', code.Where(char.IsAsciiLetterOrDigit)
        .Select(c => char.IsAsciiDigit(c) ? Digits[c - '0'] : Letters[char.ToUpperInvariant(c) - 'A']));

    /// <summary>121.900 is said "decimal nine", but 118.305 and 121.725 are said in full.</summary>
    private static string Trim(string decimals) => decimals.TrimEnd('0') is { Length: <= 1 } shortened ? shortened.PadRight(1, '0') : decimals;

    private static string Thousands(string number)
    {
        var value = int.Parse(number.Replace(",", ""), CultureInfo.InvariantCulture);
        if (value % 100 != 0 || value == 0) return Spell(number);
        var thousands = value / 1000;
        var hundreds = value % 1000 / 100;
        return string.Join(' ', new[]
        {
            thousands > 0 ? Spell(thousands.ToString(CultureInfo.InvariantCulture)) + " thousand" : "",
            hundreds > 0 ? Digits[hundreds] + " hundred" : "",
        }.Where(part => part.Length > 0)).Replace("niner", "nine");
    }

    private static string AirbusNumber(string twoDigits) => twoDigits switch
    {
        "10" => "ten", "18" => "eighteen", "19" => "nineteen", "20" => "twenty", "21" => "twenty-one", "30" => "thirty",
        "40" => "forty", "50" => "fifty", "80" => "eighty", _ => Spell(twoDigits),
    };

    /// <summary>Matches the callsign however it is spaced: "LOT123", "LOT 123".</summary>
    private static string? CallsignPattern(string? callsign)
    {
        var parts = callsign is null ? [] : CallsignPart().Matches(callsign).Select(m => Regex.Escape(m.Value)).ToArray();
        return parts.Length == 0 || !callsign!.Any(char.IsAsciiDigit) && !callsign!.Contains('-') ? null : $@"\b{string.Join(@"[\s-]*", parts)}\b";
    }

    private static string SpeakCallsign(string callsign)
    {
        // A registration is spelled throughout.
        if (callsign.Contains('-')) return Spell(callsign);
        return string.Join(' ', CallsignPart().Matches(callsign).Select((part, index) =>
            char.IsAsciiDigit(part.Value[0]) ? Spell(part.Value)
            : index == 0 && Airlines.TryGetValue(part.Value, out var airline) ? airline
            // "Speedbird", "Wizz", "Heavy" are words; the "AB" in 12AB is not.
            : part.Length > 2 && (index == 0 || part.Value.Any(char.IsAsciiLetterLower)) && part.Value.Any(IsVowel)
                ? char.ToUpperInvariant(part.Value[0]) + part.Value[1..].ToLowerInvariant()
            : Spell(part.Value)));
    }

    /// <summary>A1, B14, SOXER7G, DLH456, 1430Z.</summary>
    private static string SpeakCode(string code)
    {
        var head = new string(code.TakeWhile(char.IsAsciiLetter).ToArray());
        var rest = Spell(code[head.Length..]);
        return head.Length switch
        {
            3 when Airlines.TryGetValue(head, out var airline) => $"{airline} {rest}",
            5 => $"{Word(head)} {rest}",
            _ => Spell(code),
        };
    }

    private static string SpeakCapitals(Match match, string text)
    {
        var word = match.Value;
        if (Abbreviations.TryGetValue(word, out var spoken)) return spoken;
        if (PlainWords.Contains(word)) return word.ToLowerInvariant();
        var next = text.AsSpan(match.Index + match.Length).TrimStart();
        var nextIsPlainWord = next.Length > 0 && char.IsAsciiLetterLower(next[0]);
        // "I say again" and "A vehicle is crossing", against "taxi via A".
        if (word == "I" && nextIsPlainWord) return word;
        if (word == "A" && nextIsPlainWord && (match.Index == 0 || text[..match.Index].TrimEnd() is [.., '.' or '!' or '?'])) return word;
        // The spelled letters of an abbreviation, or "A three twenty", are already right.
        if (word == "A" && next.StartsWith("three ")) return word;
        return word.Length <= 2 || word.Length == 4 || !word.Any(IsVowel) ? Spell(word) : Word(word);
    }

    private static string Word(string capitals) => capitals[0] + capitals[1..].ToLowerInvariant();
    private static bool IsVowel(char c) => "AEIOUYaeiouy".Contains(c);

    [GeneratedRegex(@"[*_`#""“”\[\]]")] private static partial Regex Markup();
    [GeneratedRegex(@"(?i)\b(wind\s+\d{3})\s*°?\s*/\s*(\d+)")] private static partial Regex SlashWind();
    [GeneratedRegex(@"(?i)(\d)\s*(kts?|ft|nm|hpa|inhg)\b")] private static partial Regex Unit();
    [GeneratedRegex(@"[A-Za-z]+|\d+")] private static partial Regex CallsignPart();
    [GeneratedRegex(@"\b(1[1-3]\d)\.(\d{1,3})\b")] private static partial Regex Frequency();
    [GeneratedRegex(@"\b(?:2[7-9]|3[01])\.\d\d\b")] private static partial Regex AltimeterSetting();
    [GeneratedRegex(@"(?i)\b(?:FL|flight level)\s*(\d{2,3})\b")] private static partial Regex FlightLevel();
    [GeneratedRegex(@"(?i)(?<![\d.])(?:\d{1,2},\d{3}|\d{3,5}(?=\s*(?:feet|met(?:er|re)s)\b)|(?<=\b(?:maintain|altitude|climb|descend|passing|reaching|leaving|above|below|until|(?:climb|descend)\s+to)\s+)\d{4,5})(?![\d.])")]
    private static partial Regex Quantity();
    [GeneratedRegex(@"\b(\d+)\.(\d+)\b")] private static partial Regex Decimal();
    [GeneratedRegex(@"\b1[0-2](?=\s*o'?clock)")] private static partial Regex Clock();
    [GeneratedRegex(@"\bA-?3(\d\d)(?=\b|neo)")] private static partial Regex Airbus();
    [GeneratedRegex(@"\bB-?(7\d7)\b")] private static partial Regex Boeing();
    [GeneratedRegex(@"\b(0?[1-9]|[12]\d|3[0-6])([LRC])\b")] private static partial Regex Runway();
    [GeneratedRegex(@"(?<![\w.])-(?=\d)")] private static partial Regex Minus();
    [GeneratedRegex(@"(?<=\w)/(?=\w)|(?<=\d)-(?=\w)|(?<=[A-Z])-(?=\d)")] private static partial Regex Separator();
    [GeneratedRegex(@"\b(?:[A-Z]{1,5}\d+[A-Z]{0,2}|\d+[A-Z]{1,3})\b")] private static partial Regex CodeWithDigits();
    [GeneratedRegex(@"\d+")] private static partial Regex Number();
    [GeneratedRegex(@"(?<![\w'])[A-Z]+(?![\w'])")] private static partial Regex Capitals();
    [GeneratedRegex(@"\s+([,.;:!?])")] private static partial Regex SpaceBeforePunctuation();
    [GeneratedRegex(@"\s+")] private static partial Regex Whitespace();
}
