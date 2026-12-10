using System.Globalization;

namespace Fusionary.DynamicWeb.MockPayment;

/// <summary>What the mock gateway does with a card number.</summary>
public enum MockOutcome { Approved, Declined, Error }

/// <summary>The result state of a mock capture. Maps 1:1 to DynamicWeb's OrderCaptureState.</summary>
public enum MockCaptureState { Failed, Split, Success }

/// <summary>
/// The mock gateway's rules, with no DynamicWeb types, so they are unit-testable.
/// </summary>
public static class MockGateway
{
    /// <summary>Test card that the gateway declines.</summary>
    public const string DeclineCard = "4000000000000002";

    /// <summary>Test card that makes the gateway return an error.</summary>
    public const string ErrorCard = "4000000000000119";

    /// <summary>Removes spaces and dashes. Other characters stay, so validation still rejects them.</summary>
    public static string Normalize(string? cardNumber) =>
        (cardNumber ?? string.Empty).Replace(" ", string.Empty).Replace("-", string.Empty);

    /// <summary>True when <paramref name="digits"/> is 12–19 digits and passes the Luhn check.</summary>
    public static bool IsValidCardNumber(string digits)
    {
        if (digits.Length is < 12 or > 19 || !digits.All(char.IsAsciiDigit))
            return false;

        var sum = 0;
        var doubleIt = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var d = digits[i] - '0';
            if (doubleIt && (d *= 2) > 9) d -= 9;
            sum += d;
            doubleIt = !doubleIt;
        }
        return sum % 10 == 0;
    }

    /// <summary>Card brand from the number prefix.</summary>
    public static string CardType(string digits)
    {
        if (digits.StartsWith('4')) return "Visa";
        if (digits.StartsWith("34") || digits.StartsWith("37")) return "American Express";
        if (digits.StartsWith("6011") || digits.StartsWith("65")) return "Discover";
        if (digits.Length >= 4)
        {
            var two = int.Parse(digits[..2], CultureInfo.InvariantCulture);
            var four = int.Parse(digits[..4], CultureInfo.InvariantCulture);
            if (two is >= 51 and <= 55 || four is >= 2221 and <= 2720) return "Mastercard";
        }
        return "Unknown";
    }

    /// <summary>The outcome a valid card number gets.</summary>
    public static MockOutcome Outcome(string digits) => digits switch
    {
        DeclineCard => MockOutcome.Declined,
        ErrorCard => MockOutcome.Error,
        _ => MockOutcome.Approved,
    };

    /// <summary>
    /// Checks the posted card fields. Returns null when they are valid, else a message for the form.
    /// </summary>
    public static string? Validate(string digits, string? expiry, string? cvc, DateTime today)
    {
        if (!IsValidCardNumber(digits)) return "Invalid card number.";
        if (!IsFutureExpiry(expiry, today)) return "Invalid expiry date. Use MM/YY, in the future.";
        if (cvc is null || cvc.Length is < 3 or > 4 || !cvc.All(char.IsAsciiDigit)) return "Invalid security code.";
        return null;
    }

    /// <summary>True for "MM/YY" (or "MM/YYYY") in the current month or later.</summary>
    public static bool IsFutureExpiry(string? expiry, DateTime today)
    {
        var parts = (expiry ?? string.Empty).Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var month)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            || month is < 1 or > 12)
            return false;

        if (parts[1].Length == 2) year += 2000;
        else if (parts[1].Length != 4) return false;

        return (year, month).CompareTo((today.Year, today.Month)) >= 0;
    }

    /// <summary>
    /// True when <paramref name="host"/> is in the comma-separated <paramref name="allowedHosts"/>
    /// (case-insensitive). An empty list allows no host.
    /// </summary>
    public static bool IsHostAllowed(string? host, string? allowedHosts) =>
        !string.IsNullOrWhiteSpace(host)
        && (allowedHosts ?? string.Empty)
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Contains(host, StringComparer.OrdinalIgnoreCase);

    /// <summary>A new transaction number: "MOCK-" plus 12 upper-case hex characters.</summary>
    public static string NewTransactionNumber() => "MOCK-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();

    /// <summary>A new saved-card token.</summary>
    public static string NewToken() => "mock_tok_" + Guid.NewGuid().ToString("N");

    /// <summary>
    /// The EBizCharge capture rules. All amounts are in minor units (price × 100), as DynamicWeb passes
    /// them. The order total is the price plus the external payment fee, as in DW's own full-capture check.
    /// </summary>
    public static (MockCaptureState State, string Message) Capture(string? transactionNumber, long amount, long orderPrice, long externalFee, bool final)
    {
        var orderTotal = orderPrice + externalFee;
        if (string.IsNullOrEmpty(transactionNumber)) return (MockCaptureState.Failed, "Transaction number not set");
        if (amount <= 0) return (MockCaptureState.Failed, "Amount to capture must be more than zero");
        if (amount > orderTotal) return (MockCaptureState.Failed, "Amount to capture should be less than order total");
        if (amount == orderTotal) return (MockCaptureState.Success, "Capture successful");
        return final
            ? (MockCaptureState.Success, "Split capture successful (final)")
            : (MockCaptureState.Split, "Split capture successful");
    }
}
