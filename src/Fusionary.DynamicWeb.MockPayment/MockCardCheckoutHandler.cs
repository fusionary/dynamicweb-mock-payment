using System.Net;
using System.Xml.Linq;
using Dynamicweb.Ecommerce;
using Dynamicweb.Ecommerce.Cart;
using Dynamicweb.Ecommerce.Orders;
using Dynamicweb.Ecommerce.Orders.Gateways;
using Dynamicweb.Ecommerce.Prices;
using Dynamicweb.Extensibility.AddIns;
using Dynamicweb.Extensibility.Editors;
using Dynamicweb.Frontend;
using DwContext = Dynamicweb.Context;

namespace Fusionary.DynamicWeb.MockPayment;

/// <summary>
/// Test-only card checkout handler. It copies the DW9 EBizCharge handler's behavior (Sale / AuthOnly,
/// approve / decline / error, saved cards, partial capture), but renders its own card form and calls
/// no gateway. It refuses to run on any host that is not in <see cref="AllowedHosts"/>.
/// </summary>
[AddInName("Mock card payment (test only)")]
[AddInDescription("Test-only card checkout. No money moves. Runs only on the allowed hosts.")]
public class MockCardCheckoutHandler : CheckoutHandler, IParameterOptions, ISavedCard, IRemotePartialCapture
{
    private const string Sale = "Sale";
    private const string AuthOnly = "AuthOnly";

    // The masked card number of the current request, for GetPostedInfo. Never the full number.
    private string? _maskedCardNumber;

    [AddInLabel("Transaction type"), AddInParameter("TransactionType"), AddInParameterEditor(typeof(DropDownParameterEditor), "none=false")]
    public string TransactionType { get; set; } = Sale;

    [AddInLabel("Allowed hosts (comma-separated; never a production host)"), AddInParameter("AllowedHosts"), AddInParameterEditor(typeof(TextParameterEditor), "")]
    public string AllowedHosts { get; set; } = "localhost";

    public IEnumerable<ParameterOption> GetParameterOptions(string parameterName) => parameterName == "TransactionType"
        ? [new ParameterOption(Sale, Sale), new ParameterOption(AuthOnly, AuthOnly)]
        : [];

    #region Checkout

    public override OutputResult BeginCheckout(Order order, CheckoutParameters parameters)
    {
        if (!HostAllowed(order)) return Refuse(order);
        LogEvent(order, "Mock checkout started");
        return Content(RenderForm(order, error: null));
    }

    public override OutputResult HandleRequest(Order order)
    {
        if (!HostAllowed(order)) return Refuse(order);
        if (order.Complete) return PassToCart(order);

        var request = DwContext.Current!.Request;
        if (request.QueryString["Action"] != "Submit") return Content(RenderForm(order, error: null));

        var digits = MockGateway.Normalize(request.Form["MockCardNumber"]);
        var error = MockGateway.Validate(digits, request.Form["MockExpiry"], request.Form["MockCvc"], DateTime.Today);
        if (error is not null)
        {
            LogEvent(order, "Mock card form rejected: {0}", error);
            return Content(RenderForm(order, error));
        }

        _maskedCardNumber = HideCardNumber(digits);

        switch (MockGateway.Outcome(digits))
        {
            case MockOutcome.Declined:
                LogEvent(order, "Mock gateway declined the card");
                order.TransactionStatus = "Cancelled";
                Services.Orders.Save(order);
                CheckoutDone(order); // Not complete: DW turns the order back into a cart.
                return Content(ResultPage(order, "Payment declined (test card). Your order was not placed."));

            case MockOutcome.Error:
                return Fail(order, "The test gateway returned an error. Your order was not placed.");

            default:
                Approve(order, _maskedCardNumber, MockGateway.CardType(digits), SaveCardIfAsked(order, digits));
                return PassToCart(order);
        }
    }

    /// <summary>Keeps the full card number out of the stored gateway result (the base class stores every posted field).</summary>
    protected override string GetPostedInfo(Order order) =>
        new XElement("result",
            new XElement("Gateway", "Mock"),
            new XElement("CardNumber", _maskedCardNumber ?? string.Empty)).ToString(SaveOptions.DisableFormatting);

    private void Approve(Order order, string maskedCardNumber, string cardType, int savedCardId)
    {
        var transactionNumber = MockGateway.NewTransactionNumber();
        LogEvent(order, "Mock gateway approved: {0}", transactionNumber);

        order.GatewayPaymentStatus = "Accepted";
        order.TransactionCardNumber = maskedCardNumber;
        order.TransactionCardType = cardType;
        order.TransactionAmount = order.Price.Price;
        order.TransactionStatus = "Succeeded";
        order.TransactionType = TransactionType;
        if (savedCardId > 0) order.SavedCardId = savedCardId;

        if (string.Equals(TransactionType, Sale, StringComparison.OrdinalIgnoreCase))
        {
            LogEvent(order, "Autocapturing order", DebuggingInfoType.CaptureResult);
            order.CaptureInfo = new OrderCaptureInfo(OrderCaptureInfo.OrderCaptureState.Success, "Autocapture successful");
            order.CaptureAmount = order.TransactionAmount;
        }

        SetOrderComplete(order, transactionNumber);
        CheckoutDone(order);
    }

    /// <summary>Saves the card when the order asks for it (EBizCharge rule). Returns the saved card id, or 0.</summary>
    private int SaveCardIfAsked(Order order, string digits)
    {
        var name = !string.IsNullOrWhiteSpace(order.SavedCardDraftName)
            ? order.SavedCardDraftName
            : order.DoSaveCardToken || order.IsRecurringOrderTemplate ? order.Id : string.Empty;
        if (string.IsNullOrEmpty(name)) return 0;

        var token = MockGateway.NewToken();
        if (order.CustomerAccessUserId <= 0)
        {
            order.TransactionToken = token; // Anonymous: no card list, keep the token on the order.
            return 0;
        }

        var card = Services.PaymentCard.CreatePaymentCard(order.CustomerAccessUserId, order.PaymentMethodId, name,
            MockGateway.CardType(digits), HideCardNumber(digits), token);
        return card.ID;
    }

    /// <summary>Error outcome, as EBizCharge: the order goes back to a cart at step 0, with the message.</summary>
    private ContentOutputResult Fail(Order order, string message)
    {
        LogError(order, "Mock checkout failed: {0}", message);
        order.TransactionAmount = 0;
        order.TransactionStatus = "Failed";
        order.Errors.Add(message);
        Services.Orders.Save(order);
        // Not complete: CheckoutDone downgrades to a cart, puts it back in context, and resets the step to 0.
        CheckoutDone(order);
        return Content(ResultPage(order, message));
    }

    #endregion

    #region Host guard

    private bool HostAllowed(Order order)
    {
        var host = DwContext.Current?.Request.Url.Host;
        if (MockGateway.IsHostAllowed(host, AllowedHosts)) return true;
        LogError(order, "Mock card payment refused on host '{0}' (allowed: '{1}')", host ?? "", AllowedHosts);
        return false;
    }

    /// <summary>The order stays a cart and the customer sees why.</summary>
    private ContentOutputResult Refuse(Order order)
    {
        if (!order.Complete) CheckoutDone(order);
        var host = DwContext.Current?.Request.Url.Host ?? "";
        return Content(ResultPage(order, $"Mock card payment is not allowed on this host ({host}). Your order was not placed."));
    }

    #endregion

    #region ISavedCard

    public bool SavedCardSupported(Order order) => true;

    public string UseSavedCard(Order order)
    {
        if (!HostAllowed(order)) return Refuse(order).Content;

        var card = Services.PaymentCard.GetById(order.SavedCardId);
        if (card is null || card.UserID != order.CustomerAccessUserId || card.PaymentID != order.PaymentMethodId)
        {
            LogError(order, "Saved card {0} is missing, belongs to another user, or belongs to another payment method", order.SavedCardId);
            return Fail(order, "The saved card cannot be used. Your order was not placed.").Content;
        }

        _maskedCardNumber = card.Identifier;
        Approve(order, card.Identifier, card.CardType, savedCardId: 0);

        // The cart hands this string back as page content, so redirect from the browser.
        var url = WebUtility.HtmlEncode((PassToCart(order) as RedirectOutputResult)?.RedirectUrl ?? "/");
        return $"<meta http-equiv=\"refresh\" content=\"0;url={url}\"><a href=\"{url}\">Continue</a>";
    }

    // DW deletes its own PaymentCardToken row; the mock has no remote profile to delete.
    public void DeleteSavedCard(int savedCardId) { }

    #endregion

    #region IRemotePartialCapture

    public bool CaptureSupported(Order order) => true;

    public bool SplitCaptureSupported(Order order) => true;

    public OrderCaptureInfo Capture(Order order) => Capture(order, order.Price.PricePIP + ExternalFeePip(order), true);

    // DW compares a full capture against price + external payment fee (OrderService.Capture), so the mock does too.
    private static long ExternalFeePip(Order order) => PriceHelper.ConvertToPIP(order.Currency, order.ExternalPaymentFee);

    public OrderCaptureInfo Capture(Order order, long amount, bool final)
    {
        if (order is null || string.IsNullOrEmpty(order.Id))
            return new OrderCaptureInfo(OrderCaptureInfo.OrderCaptureState.Failed, "Order not set");

        var (state, message) = MockGateway.Capture(order.TransactionNumber, amount, order.Price.PricePIP, ExternalFeePip(order), final);
        LogEvent(order, "Message=\"{0}\" Amount=\"{1:f2}\"", DebuggingInfoType.CaptureResult, message, amount / 100d);
        return new OrderCaptureInfo(state switch
        {
            MockCaptureState.Success => OrderCaptureInfo.OrderCaptureState.Success,
            MockCaptureState.Split => OrderCaptureInfo.OrderCaptureState.Split,
            _ => OrderCaptureInfo.OrderCaptureState.Failed,
        }, message);
    }

    #endregion

    #region HTML

    private static ContentOutputResult Content(string html) => new() { Content = html };

    private const string Banner =
        "<div style=\"background:#b00020;color:#fff;font-weight:700;padding:12px 16px;border-radius:6px 6px 0 0;\">" +
        "TEST PAYMENT &mdash; no money moves</div>";

    private string RenderForm(Order order, string? error)
    {
        var action = WebUtility.HtmlEncode(GetBaseUrl(order) + "&Action=Submit");
        var amount = WebUtility.HtmlEncode(order.Price.PriceFormatted);
        var errorHtml = error is null ? "" :
            $"<p role=\"alert\" style=\"color:#b00020;font-weight:600;margin:0 0 12px;\">{WebUtility.HtmlEncode(error)}</p>";

        return $"""
            <div class="mock-payment" style="max-width:480px;margin:24px auto;border:2px solid #b00020;border-radius:8px;font-family:system-ui,sans-serif;">
              {Banner}
              <form method="post" action="{action}" autocomplete="off" style="padding:16px;">
                <p style="margin:0 0 12px;">Amount: <strong>{amount}</strong></p>
                {errorHtml}
                <label style="display:block;margin:0 0 12px;">Card number
                  <input name="MockCardNumber" inputmode="numeric" required style="display:block;width:100%;padding:8px;" placeholder="4111 1111 1111 1111"></label>
                <div style="display:flex;gap:12px;">
                  <label style="flex:1;margin:0 0 12px;">Expiry (MM/YY)
                    <input name="MockExpiry" required style="display:block;width:100%;padding:8px;" placeholder="12/30"></label>
                  <label style="flex:1;margin:0 0 12px;">CVC
                    <input name="MockCvc" inputmode="numeric" required style="display:block;width:100%;padding:8px;" placeholder="123"></label>
                </div>
                <button type="submit" style="width:100%;padding:10px;background:#b00020;color:#fff;border:0;border-radius:4px;font-weight:700;">Pay {amount} (test)</button>
                <p style="font-size:.85em;color:#555;margin:12px 0 0;">Approve: 4111 1111 1111 1111. Decline: 4000 0000 0000 0002. Error: 4000 0000 0000 0119.</p>
              </form>
            </div>
            """;
    }

    private static string ResultPage(Order order, string message)
    {
        var cartUrl = WebUtility.HtmlEncode((PassToCart(order) as RedirectOutputResult)?.RedirectUrl ?? "/");
        return $"""
            <div class="mock-payment" style="max-width:480px;margin:24px auto;border:2px solid #b00020;border-radius:8px;font-family:system-ui,sans-serif;">
              {Banner}
              <div style="padding:16px;">
                <p role="alert" style="margin:0 0 16px;">{WebUtility.HtmlEncode(message)}</p>
                <a href="{cartUrl}">Return to cart</a>
              </div>
            </div>
            """;
    }

    #endregion
}
