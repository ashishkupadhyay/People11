using People.Core.Helpers;

namespace People.Core.Tests;

/// <summary>
/// The number formatter reads the country code from the ITU's list (C5 retest 3: a French number showed as
/// "+3 ..."). All numbers here are made up: fictional ranges where a country has one, else plain sequences.
/// </summary>
[TestClass]
public sealed class PhoneNumberHelperTests
{
    [TestMethod]
    [DataRow("15550123456", 1, DisplayName = "North America")]
    [DataRow("79123456789", 1, DisplayName = "Russia")]
    [DataRow("33612345678", 2, DisplayName = "France, not +3")]
    [DataRow("447700900123", 2, DisplayName = "United Kingdom")]
    [DataRow("919876543210", 2, DisplayName = "India")]
    [DataRow("4915123456789", 2, DisplayName = "Germany, not +491")]
    [DataRow("201012345678", 2, DisplayName = "Egypt")]
    [DataRow("27821234567", 2, DisplayName = "South Africa")]
    [DataRow("212612345678", 3, DisplayName = "Morocco, zone 2's three-digit codes")]
    [DataRow("351912345678", 3, DisplayName = "Portugal, not +35")]
    [DataRow("380501234567", 3, DisplayName = "Ukraine")]
    [DataRow("420601123456", 3, DisplayName = "Czechia, not +42")]
    [DataRow("5016001234", 3, DisplayName = "Belize, not +50")]
    [DataRow("5511912345678", 2, DisplayName = "Brazil")]
    [DataRow("6591234567", 2, DisplayName = "Singapore")]
    [DataRow("6421234567", 2, DisplayName = "New Zealand")]
    [DataRow("6761234567", 3, DisplayName = "Tonga, not +67")]
    [DataRow("85291234567", 3, DisplayName = "Hong Kong, not +85")]
    [DataRow("8613812345678", 2, DisplayName = "China")]
    [DataRow("8801812345678", 3, DisplayName = "Bangladesh")]
    [DataRow("905012345678", 2, DisplayName = "Turkey")]
    [DataRow("971501234567", 3, DisplayName = "United Arab Emirates, not +97")]
    [DataRow("966501234567", 3, DisplayName = "Saudi Arabia")]
    [DataRow("989121234567", 2, DisplayName = "Iran")]
    [DataRow("9771234567890", 3, DisplayName = "Nepal")]
    public void CountryCodeLength_FollowsTheItuList(string digits, int expected)
    {
        Assert.AreEqual(expected, PhoneNumberHelper.CountryCodeLength(digits));
    }

    [TestMethod]
    public void CountryCodeLength_NoCodeStartsWithZero()
    {
        Assert.AreEqual(0, PhoneNumberHelper.CountryCodeLength("0612345678"));
        Assert.AreEqual(0, PhoneNumberHelper.CountryCodeLength(""));
    }

    [TestMethod]
    [DataRow("33612345678", "+33 6 12 34 56 78", DisplayName = "France, as the phone groups it")]
    [DataRow("15550123456", "+1 555 012 3456")]
    [DataRow("919876543210", "+91 98765 43210", DisplayName = "India keeps its five and five")]
    [DataRow("447700900123", "+44 7700 900123")]
    [DataRow("4915123456789", "+49 151 2345 6789", DisplayName = "Germany: plain groups")]
    [DataRow("351912345678", "+351 912 345 678", DisplayName = "Portugal: plain groups")]
    [DataRow("6591234567", "+65 9123 4567")]
    [DataRow("971501234567", "+971 50 123 4567")]
    [DataRow("8613812345678", "+86 138 1234 5678")]
    [DataRow("5511912345678", "+55 11 91234 5678")]
    public void FormatPhoneNumber_SplitsTheCountryCodeFromTheList(string digits, string expected)
    {
        Assert.AreEqual(expected, PhoneNumberHelper.FormatPhoneNumber(digits));
        Assert.AreEqual(expected, PhoneNumberHelper.FormatPhoneNumber("+" + digits), "with a plus too");
    }

    [TestMethod]
    [DataRow("123456", "123 456")]
    [DataRow("1234567", "123 4567")]
    [DataRow("12345678", "1234 5678")]
    [DataRow("123456789", "123 456 789")]
    [DataRow("1234567890", "123 456 7890")]
    [DataRow("12345678901", "123 4567 8901")]
    [DataRow("12345", "12345")]
    public void Groups_PlainGroupsHaveNoGroupOfOneOrTwo(string national, string expected)
    {
        Assert.AreEqual(expected, string.Join(' ', PhoneNumberHelper.Groups("999", national)));
    }

    [TestMethod]
    public void FormatPhoneNumber_LeavesWhatItCannotRead()
    {
        Assert.AreEqual("+44 20 7946 0000", PhoneNumberHelper.FormatPhoneNumber("+44 20 7946 0000"), "already grouped");
        Assert.AreEqual("+33123", PhoneNumberHelper.FormatPhoneNumber("33123"), "too short for a national number");
        Assert.AreEqual(string.Empty, PhoneNumberHelper.FormatPhoneNumber("  "));
        Assert.AreEqual("abc", PhoneNumberHelper.FormatPhoneNumber("abc"));
    }
}
