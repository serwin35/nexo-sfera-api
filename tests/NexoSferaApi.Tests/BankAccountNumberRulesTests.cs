using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// The bank account number of <c>bankAccount</c> (<see cref="BankAccountNumberRules"/>): Polish NRB and IBAN check digits,
/// the stored form and the comparison key.
/// </summary>
public class BankAccountNumberRulesTests
{
    [Theory]
    [InlineData("61109010140000071219812874")]
    [InlineData("61 1090 1014 0000 0712 1981 2874")]
    [InlineData("61-1090-1014-0000-0712-1981-2874")]
    [InlineData("PL61109010140000071219812874")]
    [InlineData("pl61 1090 1014 0000 0712 1981 2874")]
    [InlineData("  PL 61 1090 1014 0000 0712 1981 2874  ")]
    public void APolishNumberIsStoredAsItsNrb(string raw)
    {
        var parsed = BankAccountNumberRules.Parse(raw);

        Assert.Null(parsed.Error);
        Assert.Equal("61109010140000071219812874", parsed.Number);
    }

    [Theory]
    [InlineData("DE89 3704 0044 0532 0130 00", "DE89370400440532013000")]
    [InlineData("gb82 west 1234 5698 7654 32", "GB82WEST12345698765432")]
    [InlineData("NO93 8601 1117 947", "NO9386011117947")]
    public void AForeignIbanIsStoredCompactAndUpperCase(string raw, string stored)
    {
        var parsed = BankAccountNumberRules.Parse(raw);

        Assert.Null(parsed.Error);
        Assert.Equal(stored, parsed.Number);
    }

    [Fact]
    public void NoValueIsNoChange()
    {
        Assert.Equal(new BankAccountNumberRules.Parsed(null, null), BankAccountNumberRules.Parse(null));
    }

    [Fact]
    public void ABlankNumberIsRefused()
    {
        Assert.Equal("bankAccount: must not be blank; omit it to keep the card's accounts.", BankAccountNumberRules.Parse("  ").Error);
    }

    [Fact]
    public void AWrongNrbCheckIsRefused()
    {
        Assert.Equal("bankAccount: 61109010140000071219812875 is not a valid Polish account number (NRB check digits).",
            BankAccountNumberRules.Parse("61 1090 1014 0000 0712 1981 2875").Error);
        Assert.Equal("bankAccount: PL61109010140000071219812875 is not a valid Polish IBAN (check digits).",
            BankAccountNumberRules.Parse("PL61 1090 1014 0000 0712 1981 2875").Error);
    }

    [Fact]
    public void AWrongIbanCheckIsRefused()
    {
        Assert.Equal("bankAccount: DE89370400440532013001 is not a valid IBAN (check digits).",
            BankAccountNumberRules.Parse("DE89 3704 0044 0532 0130 01").Error);
    }

    [Theory]
    [InlineData("1090101400000712198128", "bankAccount: 22 digits is not a Polish account number (NRB: 26 digits); send an IBAN for a foreign account.")]
    [InlineData("PL6110901014000007121981287", "bankAccount: a Polish IBAN is PL followed by 26 digits and nothing else (\"PL6110901014000007121981287\").")]
    [InlineData("PL611090101400000712198128A", "bankAccount: a Polish IBAN is PL followed by 26 digits and nothing else (\"PL611090101400000712198128A\").")]
    [InlineData("61/1090/1014", "bankAccount: only digits, letters, spaces and '-' are allowed (\"61/1090/1014\").")]
    [InlineData("konto firmowe", "bankAccount: \"konto firmowe\" is neither a Polish account number (NRB: 26 digits) nor an IBAN (two letters of the country, two check digits, then the account).")]
    public void WhatIsNeitherAnNrbNorAnIbanIsRefused(string raw, string error)
    {
        Assert.Equal(error, BankAccountNumberRules.Parse(raw).Error);
    }

    [Fact]
    public void LettersOtherThanAsciiAreRefused()
    {
        Assert.StartsWith("bankAccount: only digits, letters, spaces and '-' are allowed", BankAccountNumberRules.Parse("PL61 1090 1014 ąę").Error);
    }

    [Fact]
    public void ATooLongValueIsRefused()
    {
        Assert.Equal($"bankAccount: at most {BankAccountNumberRules.MaxInputLength} characters.",
            BankAccountNumberRules.Parse(new string('1', BankAccountNumberRules.MaxInputLength + 1)).Error);
    }

    [Fact]
    public void TheFieldIsNamedInTheMessage()
    {
        Assert.StartsWith("account: ", BankAccountNumberRules.Parse(" ", "account").Error);
    }

    [Theory]
    [InlineData("61 1090 1014 0000 0712 1981 2874", "61109010140000071219812874")]
    [InlineData("PL61109010140000071219812874", "61109010140000071219812874")]
    [InlineData("de89-3704-0044-0532-0130-00", "DE89370400440532013000")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void TheKeyIgnoresSeparatorsCaseAndThePolishPrefix(string? stored, string? key)
    {
        Assert.Equal(key, BankAccountNumberRules.Key(stored));
    }

    [Fact]
    public void NrbAndIbanChecksAgree()
    {
        Assert.True(BankAccountNumberRules.IsValidNrb("61109010140000071219812874"));
        Assert.False(BankAccountNumberRules.IsValidNrb("61109010140000071219812875"));
        Assert.False(BankAccountNumberRules.IsValidNrb("6110901014000007121981287"));
        Assert.True(BankAccountNumberRules.IsValidIban("PL61109010140000071219812874"));
        Assert.False(BankAccountNumberRules.IsValidIban("pl61109010140000071219812874"));
    }
}
