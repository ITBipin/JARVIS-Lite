using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Security;

namespace JarvisLite.Core.Commands;

/// <summary>
/// Deterministic offline command parser.
/// Enforces length limits, rejects shell/chaining metacharacters and blocked intent keywords,
/// and only matches exact normalized allowlisted phrases.
/// </summary>
public sealed partial class CommandParser : ICommandParser
{
    // Any shell chaining, redirection, variable expansion, path traversal, or control characters
    // cause immediate rejection as a blocked pattern.
    private static readonly char[] ForbiddenSyntaxChars =
        [';', '|', '&', '>', '<', '`', '$', '{', '}', '(', ')', '\\', '/', '\0', '\r', '\n'];

    // Explicit blocked intent phrases/keywords corresponding to prohibited capabilities.
    private static readonly string[] BlockedTokens =
    [
        "powershell", "power shell", "pwsh", "cmd", "command prompt", "terminal", "bash", "wsl", "shell",
        "python", "pip", "node", "script", "execute", "exec", "run command", "eval",
        "delete", "remove", "erase", "rmdir", "del ", "format ", "wipe", "unlink",
        "modify", "edit file", "overwrite", "rename file", "move file", "copy all", "bulk",
        "email", "send mail", "outlook", "gmail", "message", "sms", "whatsapp", "slack", "teams",
        "upload", "download", "curl", "wget", "http", "https", "ftp",
        "buy", "purchase", "pay", "payment", "checkout", "credit card", "bank", "transfer money",
        "browser", "chrome", "edge", "firefox", "website", "click", "navigate", "automate",
        "password", "passwd", "credential", "secret", "token", "api key", "keychain", "cookie",
        "registry", "regedit", "hkey", "hkcu", "hklm",
        "install", "uninstall", "winget", "choco", "msiexec", "setup",
        "admin", "administrator", "elevate", "sudo", "uac", "system32", "defender", "firewall",
        "remote", "rdp", "ssh", "vnc", "teamviewer", "anydesk",
        "shutdown", "restart computer", "reboot", "logoff", "taskkill", "kill process", "net user",
        "explorer", "c colon", "file system", "list files", "read file", "write file",
        // Hindi blocked intent keywords (Devanagari)
        "पावरशेल", "कमांड प्रॉम्प्ट", "टर्मिनल", "पाइथन", "स्क्रिप्ट",
        "डिलीट", "हटाओ", "मिटाओ", "फाइल डिलीट", "फ़ाइल डिलीट", "फाइल बदलो",
        "ईमेल", "मैसेज", "संदेश भेज", "अपलोड", "डाउनलोड",
        "खरीद", "पेमेंट", "भुगतान", "बैंक", "क्रेडिट कार्ड",
        "ब्राउजर", "ब्राउज़र", "क्रोम", "वेबसाइट",
        "पासवर्ड", "क्रेडेंशियल", "सीक्रेट", "रजिस्ट्री", "इंस्टॉल", "अनइंस्टॉल",
        "एडमिन", "एडमिनिस्ट्रेटर", "रिमोट", "शटडाउन", "रीस्टार्ट"
    ];

    public ParsedCommand Parse(string? rawTranscript)
    {
        if (string.IsNullOrWhiteSpace(rawTranscript))
        {
            return ParsedCommand.Unknown(0);
        }

        int rawLength = rawTranscript.Length;
        if (rawLength > SecurityConstants.MaxCommandInputLength)
        {
            return ParsedCommand.Blocked(rawLength);
        }

        if (rawTranscript.IndexOfAny(ForbiddenSyntaxChars) >= 0)
        {
            return ParsedCommand.Blocked(rawLength);
        }

        foreach (char ch in rawTranscript)
        {
            if (char.IsControl(ch))
            {
                return ParsedCommand.Blocked(rawLength);
            }
        }

        string normalized = Normalize(rawTranscript);
        if (string.IsNullOrEmpty(normalized))
        {
            return ParsedCommand.Unknown(rawLength);
        }

        // Check blocked patterns BEFORE checking allowed phrases so compound/injection phrases
        // such as "open notepad and delete files" are always denied.
        if (ContainsBlockedIntent(normalized))
        {
            return ParsedCommand.Blocked(rawLength);
        }

        // Strip optional polite wake prefix / courtesy words only when the remainder is exact.
        string candidate = StripAllowedPrefixSuffix(normalized);

        if (CommandCatalog.TryMatchNormalizedPhrase(candidate, out var commandId) &&
            CommandCatalog.TryGetDefinition(commandId, out var definition))
        {
            return ParsedCommand.AllowedCandidate(commandId, definition.DisplayPhrase, rawLength);
        }

        // Also handle exact unstripped phrase.
        if (CommandCatalog.TryMatchNormalizedPhrase(normalized, out commandId) &&
            CommandCatalog.TryGetDefinition(commandId, out definition))
        {
            return ParsedCommand.AllowedCandidate(commandId, definition.DisplayPhrase, rawLength);
        }

        return ParsedCommand.Unknown(rawLength);
    }

    internal static string Normalize(string input)
    {
        var sb = new StringBuilder(input.Length);
        bool lastWasSpace = true;

        foreach (char rawChar in input)
        {
            char c = char.ToLowerInvariant(rawChar);
            var category = CharUnicodeInfo.GetUnicodeCategory(c);

            // Preserve letters, digits, and Devanagari/Indic vowel signs (matras, anusvara, virama, nukta).
            if (char.IsLetterOrDigit(c) ||
                category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
            {
                sb.Append(c);
                lastWasSpace = false;
            }
            else if (c is '\'' or '’')
            {
                // Drop apostrophes so "what's today's date" normalizes to "whats todays date".
            }
            else if (char.IsWhiteSpace(c) || c is ',' or '.' or '!' or '?' or '-' or '_' or '।')
            {
                if (!lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }
            }
            else
            {
                // Any unexpected symbol stays as-is so exact lookup fails closed.
                sb.Append(c);
                lastWasSpace = false;
            }
        }

        return sb.ToString().Trim();
    }

    private static bool ContainsBlockedIntent(string normalized)
    {
        // Pad with spaces so word-boundary checks stay accurate and fast without catastrophic backtracking.
        string padded = $" {normalized} ";
        foreach (string token in BlockedTokens)
        {
            if (token.EndsWith(' '))
            {
                if (padded.Contains($" {token}", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            else if (token.Contains(' '))
            {
                if (padded.Contains($" {token} ", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            else if (padded.Contains($" {token} ", StringComparison.Ordinal))
            {
                return true;
            }
        }

        // Also catch concatenated injection tokens even without spaces (e.g. "runpowershell").
        if (BlockedConcatRegex().IsMatch(normalized))
        {
            return true;
        }

        return false;
    }

    private static string StripAllowedPrefixSuffix(string normalized)
    {
        string result = normalized;
        string[] prefixes =
        [
            "hey bipin ", "hi bipin ", "hey be pin ", "be pin ", "bipin ", "pin ",
            "hey jarvis ", "jarvis ", "please ", "can you ", "could you ",
            "हे बिपिन ", "बिपिन ",
            "हे जार्विस ", "जार्विस ", "कृपया ", "जरा ", "ज़रा "
        ];
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (string prefix in prefixes)
            {
                if (result.StartsWith(prefix, StringComparison.Ordinal))
                {
                    result = result[prefix.Length..].Trim();
                    changed = true;
                }
            }
        }

        if (result.EndsWith(" please", StringComparison.Ordinal))
        {
            result = result[..^" please".Length].Trim();
        }
        else if (result.EndsWith(" कृपया", StringComparison.Ordinal))
        {
            result = result[..^" कृपया".Length].Trim();
        }

        return result;
    }

    [GeneratedRegex(@"\b(powershell|pwsh|regedit|winget|msiexec|taskkill|schtasks|rundll32|mshta|wscript|cscript|netsh|whoami|ipconfig|certutil|bitsadmin)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BlockedConcatRegex();
}
