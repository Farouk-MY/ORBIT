using System.Text;
using System.Windows;

namespace Orbit.P005.Studio;

public static class BidiTextHelper
{
    private const char LeftToRightIsolate = '\u2066';
    private const char PopDirectionalIsolate = '\u2069';

    public static FlowDirection GetPromptFlowDirection(string language) =>
        language switch
        {
            "ar-TN" or "ar-MSA" or "mix-TN-FR-EN" => FlowDirection.RightToLeft,
            _ => FlowDirection.LeftToRight
        };

    public static string FormatPromptForDisplay(string text, string language)
    {
        if (language != "mix-TN-FR-EN" || string.IsNullOrEmpty(text))
        {
            return text;
        }

        // In RTL mixed-language prompts, isolate contiguous LTR technical/Latin phrases (e.g. "VS Code", "git status", "Orbit,")
        // using Unicode U+2066 (LRI) ... U+2069 (PDI) so the full sentence reads naturally right-to-left while keeping Latin words in order.
        var sb = new StringBuilder(text.Length + 24);
        int i = 0;
        while (i < text.Length)
        {
            if (IsLtrStartChar(text[i]))
            {
                int start = i;
                int lastStrongEnd = i + 1;
                i++;
                while (i < text.Length)
                {
                    char c = text[i];
                    if (IsArabicChar(c))
                    {
                        break;
                    }
                    if (IsLtrChar(c))
                    {
                        lastStrongEnd = i + 1;
                        i++;
                    }
                    else if (c is ' ' or '-' or '_' or '.' or '/' or ':' or ',' or '\'' or '"')
                    {
                        // Keep internal spaces/punctuation inside the same LTR run only if followed by another LTR token
                        int peek = i;
                        while (peek < text.Length && (text[peek] is ' ' or '-' or '_' or '.' or '/' or ':' or ',' or '\'' or '"'))
                        {
                            peek++;
                        }
                        if (peek < text.Length && IsLtrStartChar(text[peek]))
                        {
                            i = peek;
                        }
                        else
                        {
                            // Include trailing comma/punctuation attached directly to an LTR word (e.g. "Orbit,")
                            if (c is ',' or '.' or ':' or '?' or '!')
                            {
                                lastStrongEnd = i + 1;
                                i++;
                            }
                            break;
                        }
                    }
                    else
                    {
                        break;
                    }
                }

                sb.Append(LeftToRightIsolate);
                sb.Append(text, start, lastStrongEnd - start);
                sb.Append(PopDirectionalIsolate);
                if (i > lastStrongEnd)
                {
                    sb.Append(text, lastStrongEnd, i - lastStrongEnd);
                }
            }
            else
            {
                sb.Append(text[i]);
                i++;
            }
        }

        return sb.ToString();
    }

    public static string GetLanguageDisplayName(string language) =>
        language switch
        {
            "ar-TN" => "Tunisian Derja (ar-TN)",
            "mix-TN-FR-EN" => "Mixed Derja / FR / EN (mix-TN-FR-EN)",
            "fr-FR" => "French (fr-FR)",
            "en-US" => "English (en-US)",
            "ar-MSA" => "Modern Standard Arabic (ar-MSA)",
            _ => language
        };

    private static bool IsArabicChar(char c) =>
        (c >= '\u0600' && c <= '\u06FF') ||
        (c >= '\u0750' && c <= '\u077F') ||
        (c >= '\u08A0' && c <= '\u08FF') ||
        (c >= '\uFB50' && c <= '\uFDFF') ||
        (c >= '\uFE70' && c <= '\uFEFF');

    private static bool IsLtrStartChar(char c) =>
        (c >= 'A' && c <= 'Z') ||
        (c >= 'a' && c <= 'z') ||
        (c >= '0' && c <= '9') ||
        (c >= '\u00C0' && c <= '\u024F') || // Latin extended (French accents)
        (c >= '\u0400' && c <= '\u04FF');   // Cyrillic token in original corpus item U055

    private static bool IsLtrChar(char c) =>
        IsLtrStartChar(c) || c is '+' or '#';
}
