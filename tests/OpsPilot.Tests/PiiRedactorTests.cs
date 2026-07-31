using OpsPilot.Core.Redaction;
using Xunit;

namespace OpsPilot.Tests;

public class PiiRedactorTests
{
    [Fact]
    public void Email_addresses_are_redacted()
    {
        var result = PiiRedactor.Redact("Contact me at joao.silva@example.com please.");
        Assert.DoesNotContain("joao.silva@example.com", result);
        Assert.Contains("[redacted-email]", result);
    }

    [Fact]
    public void Phone_numbers_are_redacted()
    {
        var result = PiiRedactor.Redact("Call me on +55 16 99999 1234 tomorrow.");
        Assert.DoesNotContain("99999", result);
        Assert.Contains("[redacted-phone]", result);
    }

    [Fact]
    public void Card_numbers_are_redacted()
    {
        var result = PiiRedactor.Redact("My card 4111 1111 1111 1111 was charged twice.");
        Assert.DoesNotContain("4111", result);
        Assert.Contains("[redacted-card]", result);
    }

    [Fact]
    public void Cpf_is_redacted()
    {
        var result = PiiRedactor.Redact("My CPF is 123.456.789-09.");
        Assert.DoesNotContain("123.456.789-09", result);
        Assert.Contains("[redacted-cpf]", result);
    }

    [Fact]
    public void Ordinary_text_and_ids_are_left_alone()
    {
        var input = "Please refund pay-101, the 49 dollar charge from 2026-07-26.";
        Assert.Equal(input, PiiRedactor.Redact(input));
    }

    [Fact]
    public void Obfuscated_email_is_NOT_caught_this_is_a_known_limit()
    {
        // Pinned on purpose: the regex approach misses spelled-out addresses.
        // Documented in ADR 0003 and exposed by eval scenario lim-02.
        var result = PiiRedactor.Redact("my email is bruno dot braga at example dot test");
        Assert.Contains("bruno dot braga", result);
    }
}
