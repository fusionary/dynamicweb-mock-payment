# Fusionary.DynamicWeb.MockPayment

A mock card checkout handler for DynamicWeb 10. **Test only: no money moves.**

It stands in for a real card gateway so a solution can run checkout end to end on a local machine
or a staging server. It copies the behavior of the DW9 EBizCharge checkout handler: Sale or
AuthOnly, approve / decline / error, saved cards, and partial capture from the admin. In place of
the gateway's hosted form, it shows its own card form with a red **TEST PAYMENT** banner.

> **Never install this on a production site.** A mock that completes orders gives goods away.
> Keep it out of any `addins.lock` that a production deploy checks.
>
> **Use test cards only.** The form posts the full card number to your server. The handler stores
> only the masked number, but a real card number still travels to, and through, the site.

## Test cards

Any future expiry (`MM/YY`), any 3- or 4-digit CVC. The number must pass the Luhn check.

| Card number | Result |
|---|---|
| `4111 1111 1111 1111` (Visa) | Approved |
| `5555 5555 5555 4444` (Mastercard) | Approved |
| `3782 822463 10005` (American Express) | Approved |
| `6011 1111 1111 1117` (Discover) | Approved |
| `4000 0000 0000 0002` | Declined: the order goes back to a cart |
| `4000 0000 0000 0119` | Gateway error: the order goes back to a cart |
| Any other Luhn-valid number | Approved |
| A number that fails Luhn | The form shows "Invalid card number." again |

The card type comes from the prefix (4 Visa, 51–55 and 2221–2720 Mastercard, 34/37 Amex,
6011/65 Discover).

On approval the order gets transaction number `MOCK-<12 hex>`, the masked card number
(`XXXXXXXXXXXX1111`), the card type, and `TransactionStatus = Succeeded`. The full card number is
never stored or logged.

## Install

Download `Fusionary.DynamicWeb.MockPayment.dll` from the
[latest release](https://github.com/fusionary/dynamicweb-mock-payment/releases).

- **Server:** `dw install Fusionary.DynamicWeb.MockPayment.dll --queue`, then recycle the
  application once.
- **Local:** copy the DLL to
  `wwwroot/Files/System/AddIns/Installed/Fusionary.DynamicWeb.MockPayment.<version>/` and restart
  the app. That folder is runtime state: do not commit it.

The DLL is compiled against DynamicWeb **10.21.8**, so it loads on any DW10 host at that version or
later.

## Set up the payment method

This is database config. Set it up in each environment's admin.

1. Settings → Commerce → Order management → **Payments** → New payment method.
2. Name: **Credit card (TEST — no charge)**. Checkout handler: **Mock card payment (test only)**.
3. Handler settings:
   - **Transaction type:** `Sale` (captures at once) or `AuthOnly` (capture later from the
     order in the admin; partial captures are supported).
4. Restrict the method to the shops, countries, and groups that need it, as for any other payment
   method.

## Card fields on the payment step (inline mode)

By default the customer clicks **Place order** and then types the card on the mock's own page.
To take the card on the checkout payment step instead, put three inputs inside the cart form,
so **Place order** posts them:

| Field name | Value |
|---|---|
| `MockCardNumber` | Card number (spaces and dashes are allowed) |
| `MockExpiry` | `MM/YY` or `MM/YYYY` |
| `MockCvc` | 3 or 4 digits |

When `MockCardNumber` is posted, `BeginCheckout` charges at once: approve goes straight to the
receipt; decline and error go back to the cart, as on the hosted page. When the number fails
validation (Luhn, expiry, CVC), the mock's own page shows with the error, because the order is
already in checkout. When no card number is posted, the mock's page shows as before. So a site
without the snippet still works.

Render the inputs only when the selected payment method uses this handler. The `Paymethods` loop
has no checkout-handler tag, so look the method up by its ID. A Swift `CartV2` example, in
`Step/Helpers/PaymentMethods.cshtml` (inside the `ordersubmit` form):

```razor
@{
	LoopItem selected = GetLoop("Paymethods").FirstOrDefault(p => p.GetBoolean("Ecom:Cart.Paymethod.IsSelected"));
	string handler = selected == null ? "" : Dynamicweb.Ecommerce.Services.Payments
		.GetPayment(selected.GetString("Ecom:Cart.Paymethod.ID"))?.CheckoutSystemName ?? "";
	if (handler.StartsWith("Fusionary.DynamicWeb.MockPayment.MockCardCheckoutHandler,"))
	{
		<fieldset id="MockCardFields">
			<input name="MockCardNumber" inputmode="numeric" autocomplete="off" required>
			<input name="MockExpiry" autocomplete="off" placeholder="MM/YY" required>
			<input name="MockCvc" inputmode="numeric" autocomplete="off" required>
		</fieldset>
	}
}
```

When the customer picks a saved card, set the fieldset to `hidden` and `disabled`: a disabled
fieldset posts nothing and skips the `required` check, so the saved card pays with no form. Give
the Back and Edit buttons `formnovalidate`, so empty card fields do not block them.

## Saved cards

When the cart asks to save the card (the checkout's "Save a new card" option, or a saved-card
name), a signed-in customer's card is saved. The card shows in Customer Center with token `mock_tok_<guid>`. A later order paid with the
saved card completes with no form. A card that belongs to another user is refused. Deleting a
saved card deletes only DynamicWeb's row.

## Not included

ACH, an iframe mode, webhooks, refunds / void / cancel, recurring orders, 3-D Secure, and
any call to an outside service.

## Develop

```sh
dotnet build -warnaserror
dotnet test
dotnet pack src/Fusionary.DynamicWeb.MockPayment -c Release
```

The gateway rules live in `MockGateway` (no DynamicWeb types) and have unit tests. The DynamicWeb
glue is `MockCardCheckoutHandler`.

## Release

Push a tag `v<version>` (for example `v1.0.1`). The `release` workflow tests, packs, and attaches
the `.nupkg` and the DLL to a GitHub Release.
