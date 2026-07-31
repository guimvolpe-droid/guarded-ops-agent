using System.Text.RegularExpressions;

namespace OpsPilot.Core.Redaction;

/// <summary>
/// Regex-based PII redaction applied to the user message before it reaches any LLM adapter
/// or the database. Deliberately simple and deliberately declared as limited: it catches
/// well-formed emails, phone numbers, card numbers and BR CPF, and it misses obfuscated
/// forms ("john dot doe at example dot com"). See docs/adr/0003.
/// </summary>
public static partial class PiiRedactor
{
    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailRegex();

    // Card-shaped digit runs: three groups of four plus 1-7 more digits (13-19 total).
    [GeneratedRegex(@"\b\d{4}[ -]?\d{4}[ -]?\d{4}[ -]?\d{1,7}\b")]
    private static partial Regex CardRegex();

    // BR CPF: 000.000.000-00 (also without punctuation when exactly 11 digits).
    [GeneratedRegex(@"\b\d{3}\.\d{3}\.\d{3}-\d{2}\b")]
    private static partial Regex CpfRegex();

    // Phone numbers: international or local with separators, at least 8 digits total.
    [GeneratedRegex(@"(?<!\d)\+?\d{1,3}[ .-]?\(?\d{2,4}\)?[ .-]?\d{3,5}[ .-]?\d{4}(?!\d)")]
    private static partial Regex PhoneRegex();

    public static string Redact(string input)
    {
        // Order matters: cards and CPF first so their digit runs are not half-eaten
        // by the phone pattern.
        var result = EmailRegex().Replace(input, "[redacted-email]");
        result = CpfRegex().Replace(result, "[redacted-cpf]");
        result = CardRegex().Replace(result, "[redacted-card]");
        result = PhoneRegex().Replace(result, "[redacted-phone]");
        return result;
    }
}
