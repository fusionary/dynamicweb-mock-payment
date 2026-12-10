using System.Text.RegularExpressions;

namespace Fusionary.DynamicWeb.MockPayment.Tests;

public class MockGatewayTests
{
    private static readonly DateTime Today = new(2026, 12, 10);

    [Theory]
    [InlineData("4111111111111111", true)]
    [InlineData("5555555555554444", true)]
    [InlineData("378282246310005", true)]
    [InlineData("6011111111111117", true)]
    [InlineData("4000000000000002", true)]
    [InlineData("4000000000000119", true)]
    [InlineData("4111111111111112", false)] // Luhn fails
    [InlineData("41111111111", false)]      // too short
    [InlineData("4111a11111111111", false)] // not digits
    [InlineData("", false)]
    public void IsValidCardNumber_checks_luhn_length_and_digits(string digits, bool expected) =>
        Assert.Equal(expected, MockGateway.IsValidCardNumber(digits));

    [Fact]
    public void Normalize_removes_spaces_and_dashes_only() =>
        Assert.Equal("4111111111111111x", MockGateway.Normalize("4111 1111-1111 1111x"));

    [Theory]
    [InlineData("4111111111111111", MockOutcome.Approved)]
    [InlineData("5555555555554444", MockOutcome.Approved)]
    [InlineData("378282246310005", MockOutcome.Approved)]
    [InlineData("6011111111111117", MockOutcome.Approved)]
    [InlineData("4000000000000002", MockOutcome.Declined)]
    [InlineData("4000000000000119", MockOutcome.Error)]
    [InlineData("4242424242424242", MockOutcome.Approved)] // any other valid number
    public void Outcome_follows_the_test_card(string digits, MockOutcome expected) =>
        Assert.Equal(expected, MockGateway.Outcome(digits));

    [Theory]
    [InlineData("4111111111111111", "Visa")]
    [InlineData("5555555555554444", "Mastercard")]
    [InlineData("5105105105105100", "Mastercard")]
    [InlineData("2221000000000009", "Mastercard")]
    [InlineData("2720990000000007", "Mastercard")]
    [InlineData("378282246310005", "American Express")]
    [InlineData("341111111111111", "American Express")]
    [InlineData("6011111111111117", "Discover")]
    [InlineData("6500000000000002", "Discover")]
    [InlineData("3530111333300000", "Unknown")]
    public void CardType_comes_from_the_prefix(string digits, string expected) =>
        Assert.Equal(expected, MockGateway.CardType(digits));

    [Theory]
    [InlineData("12/26", true)]  // this month
    [InlineData("01/30", true)]
    [InlineData("12/2030", true)]
    [InlineData("11/26", false)] // last month
    [InlineData("13/30", false)]
    [InlineData("1230", false)]
    [InlineData("12/300", false)]
    [InlineData(null, false)]
    public void IsFutureExpiry(string? expiry, bool expected) =>
        Assert.Equal(expected, MockGateway.IsFutureExpiry(expiry, Today));

    [Theory]
    [InlineData("4111111111111111", "12/30", "123", null)]
    [InlineData("4111111111111111", "12/30", "1234", null)]
    [InlineData("4111111111111112", "12/30", "123", "Invalid card number.")]
    [InlineData("4111111111111111", "01/20", "123", "Invalid expiry date. Use MM/YY, in the future.")]
    [InlineData("4111111111111111", "12/30", "12", "Invalid security code.")]
    [InlineData("4111111111111111", "12/30", "12a", "Invalid security code.")]
    public void Validate_returns_the_first_problem(string digits, string expiry, string cvc, string? expected) =>
        Assert.Equal(expected, MockGateway.Validate(digits, expiry, cvc, Today));

    [Theory]
    [InlineData("localhost", "localhost", true)]
    [InlineData("LocalHost", "localhost", true)]
    [InlineData("staging.example.com", "localhost, staging.example.com", true)]
    [InlineData("www.example.com", "localhost, staging.example.com", false)]
    [InlineData("localhost", "example.com", false)]
    [InlineData("localhost", "", false)]   // empty list allows nothing
    [InlineData("localhost", null, false)]
    [InlineData("", "localhost", false)]
    [InlineData("local", "localhost", false)] // no partial match
    public void IsHostAllowed_matches_whole_host_names(string host, string? allowed, bool expected) =>
        Assert.Equal(expected, MockGateway.IsHostAllowed(host, allowed));

    [Fact]
    public void Capture_fails_without_a_transaction_number() =>
        Assert.Equal(MockCaptureState.Failed, MockGateway.Capture("", 100, 1000, 0, true).State);

    [Fact]
    public void Capture_fails_when_amount_is_more_than_the_order_total() =>
        Assert.Equal(MockCaptureState.Failed, MockGateway.Capture("MOCK-1", 1001, 1000, 0, true).State);

    [Fact]
    public void Capture_fails_for_zero_amount() =>
        Assert.Equal(MockCaptureState.Failed, MockGateway.Capture("MOCK-1", 0, 1000, 0, true).State);

    [Fact]
    public void Capture_part_not_final_is_split() =>
        Assert.Equal(MockCaptureState.Split, MockGateway.Capture("MOCK-1", 400, 1000, 0, false).State);

    [Fact]
    public void Capture_part_final_is_success() =>
        Assert.Equal(MockCaptureState.Success, MockGateway.Capture("MOCK-1", 600, 1000, 0, true).State);

    [Fact]
    public void Capture_full_amount_is_success() =>
        Assert.Equal(MockCaptureState.Success, MockGateway.Capture("MOCK-1", 1000, 1000, 0, false).State);

    [Fact]
    public void Capture_full_amount_includes_the_external_payment_fee() =>
        Assert.Equal(MockCaptureState.Success, MockGateway.Capture("MOCK-1", 1050, 1000, 50, false).State);

    [Fact]
    public void Capture_price_only_with_a_fee_is_a_split() =>
        Assert.Equal(MockCaptureState.Split, MockGateway.Capture("MOCK-1", 1000, 1000, 50, false).State);

    [Fact]
    public void Capture_fails_above_price_plus_fee() =>
        Assert.Equal(MockCaptureState.Failed, MockGateway.Capture("MOCK-1", 1051, 1000, 50, true).State);

    [Fact]
    public void NewTransactionNumber_has_the_mock_format()
    {
        var a = MockGateway.NewTransactionNumber();
        Assert.Matches(new Regex("^MOCK-[0-9A-F]{12}$"), a);
        Assert.NotEqual(a, MockGateway.NewTransactionNumber());
    }

    [Fact]
    public void NewToken_has_the_mock_prefix() =>
        Assert.StartsWith("mock_tok_", MockGateway.NewToken());
}
