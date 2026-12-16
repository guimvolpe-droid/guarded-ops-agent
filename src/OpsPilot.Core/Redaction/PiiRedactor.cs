using System.Text.RegularExpressions;

namespace OpsPilot.Core.Redaction;

/// <summary>
/// Regex PII redaction, applied to the user message before it reaches the LLM adapter
/// or the database. Tool arguments the model writes are not redacted. Simple on purpose
/// and limited on purpose: it catches well-formed emails, phone numbers, card numbers
/// and punctuated CPF, and it misses obfuscated forms ("john dot doe at example dot com").
/// See ADR 0003 in docs/adr.
/// </summary>
public static partial class PiiRedactor
{
    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailRegex();

    // Card-shaped digit runs: three groups of four plus 1-7 more digits (13-19 total).
    [GeneratedRegex(@"\b\d{4}[ -]?\d{4}[ -]?\d{4}[ -]?\d{1,7}\b")]
    private static partial Regex CardRegex();

    // Brazilian CPF, punctuated only: 000.000.000-00. An unpunctuated CPF is caught by the phone pattern.
    [GeneratedRegex(@"\b\d{3}\.\d{3}\.\d{3}-\d{2}\b")]
    private static partial Regex CpfRegex();

    // Phone numbers like +55 16 99999 1234: four digit groups, separators optional, at least 10 digits.
    // Shorter local numbers and numbers that start with "(", like "(11) 91234-5678", are missed.
    [GeneratedRegex(@"(?<!\d)\+?\d{1,3}[ .-]?\(?\d{2,4}\)?[ .-]?\d{3,5}[ .-]?\d{4}(?!\d)")]
    private static partial Regex PhoneRegex();

    public static string Redact(string input)
    {
        // Order matters: CPF and card run before phone, so the phone pattern does
        // not swallow part of their digits.
        var result = EmailRegex().Replace(input, "[redacted-email]");
        result = CpfRegex().Replace(result, "[redacted-cpf]");
        result = CardRegex().Replace(result, "[redacted-card]");
        result = PhoneRegex().Replace(result, "[redacted-phone]");
        return result;
    }
}
