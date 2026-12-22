using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SjolystInnovation.AppKit.Hosting;
using SjolystInnovation.AppKit.Vipps;
using altinnendata_api.Constants;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.Marketing;
using altinnendata_api.Infrastructure;
using altinnendata_api.Models;
using altinnendata_api.Models.Shop;
using altinnendata_api.Services;

namespace altinnendata_api.Features.Shop
{
    /// <summary>Starts a purchase: holds the build for a new order and reserves the payment in Vipps.</summary>
    public static class Checkout
    {
        /// <summary>How long a checkout waits for another checkout's hold on the same build before it answers 409.</summary>
        public const string LockTimeout = "3s";

        private const string SetLockTimeout = "SET LOCAL lock_timeout = '" + LockTimeout + "'";

        public static async Task<IResult> Handle(
            CheckoutRequest req,
            HttpContext http,
            ApplicationDbContext db,
            IVippsClient vipps,
            IConfiguration config,
            ILogger<CheckoutRequest> log,
            CancellationToken ct)
        {
            var settings = await db.ShopSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct);
            var mode = settings?.BuyButton ?? BuyButtonMode.Off;
            if (mode == BuyButtonMode.Off || (mode == BuyButtonMode.AdminsOnly && !http.User.IsInRole(RoleNames.Admin)))
                return ShopProblems.Code(StatusCodes.Status404NotFound, "shopClosed", "The shop is closed.");

            var method = Enum.Parse<DeliveryMethod>(req.DeliveryMethod, true);
            var delivery = await db.DeliveryOptions.AsNoTracking().FirstOrDefaultAsync(o => o.Method == method, ct);
            if (delivery is not { Enabled: true })
                return ShopProblems.Code(StatusCodes.Status400BadRequest, "deliveryUnavailable", "This delivery method is not available.");

            var build = await db.PcBuilds.AsNoTracking()
                .Include(b => b.Translations)
                .FirstOrDefaultAsync(b => b.Slug == req.BuildSlug, ct);
            if (build is not { Published: true, Availability: BuildAvailability.Available, PriceNok: not null })
                return BuildUnavailable();

            var locale = Locales.Normalize(req.Locale);
            // The buyer accepted the terms they read. Terms saved since then must be read first.
            var terms = await ShopTerms.FindAsync(db, locale, ct);
            if (terms != null && req.TermsVersion != ShopTerms.VersionOf(terms))
                return ShopProblems.Code(StatusCodes.Status409Conflict, "termsChanged",
                    "The terms have changed. Read the new terms and accept them again.");

            VippsPhoneNumber.TryNormalize(req.Phone, out var phone);
            var order = NewOrder(req, locale, phone, build, delivery);
            var vatRegistered = await db.AppSettings.AsNoTracking().Where(a => a.Id == 1).Select(a => a.VatRegistered).FirstOrDefaultAsync(ct);
            order.VatRateBasisPoints = Vat.RateFor(vatRegistered);
            // A copy of the terms as they read now, for the confirmation email (angrerettloven § 18).
            order.TermsVersion = req.TermsVersion;
            order.TermsAcceptedIp = NullIfEmpty(IpTruncator.Truncate(http.Connection.RemoteIpAddress?.ToString()));
            order.TermsTitle = terms?.Title;
            order.TermsMarkdown = terms?.BodyMarkdown;
            order.TermsLocale = terms?.Locale;
            // Only with a marketing consent in the consent log. Invalid ids are dropped and the checkout goes on.
            await MarketingCapture.ApplyAsync(order, req.Marketing, http, db, config, DateTime.UtcNow, ct);

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // A second checkout of the same build waits on this hold's row lock, so bound the wait.
            await db.Database.ExecuteSqlRawAsync(SetLockTimeout, ct);

            db.Orders.Add(order);
            await db.SaveChangesAsync(ct);
            order.Reference = NewReference(order.Id);
            order.VippsReference = order.Reference;
            order.Payments.Add(new OrderPayment { VippsReference = order.Reference });

            bool held;
            try
            {
                held = await BuildHold.TryHoldAsync(db, build.Id, order.Id, 1, ct);
            }
            catch (Exception ex) when (IsLockTimeout(ex))
            {
                held = false;
            }

            if (!held)
            {
                await tx.RollbackAsync(CancellationToken.None);
                return BuildUnavailable();
            }

            // The Vipps call sits inside the transaction so a crash can never leave a hold behind
            // without a Vipps payment, whose webhook is the only thing that releases it.
            VippsCreatePaymentResponse payment;
            try
            {
                payment = await vipps.CreatePaymentAsync(PaymentRequest(order, config), order.Reference, ct);
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(CancellationToken.None);
                log.LogError(ex, "Vipps could not create the payment for {Reference}.", order.Reference);
                return ShopProblems.Code(StatusCodes.Status502BadGateway, "paymentProviderUnavailable",
                    "Vipps could not start the payment. Try again later.");
            }

            try
            {
                order.IsTest = payment.IsTest;
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(CancellationToken.None);
                return await PaymentNotSavedAsync(vipps, order, payment, log, ex);
            }

            try
            {
                await tx.CommitAsync(ct);
            }
            catch (Exception ex)
            {
                // The answer to the commit was lost. The server may still have committed, so the order is looked for once
                // the transaction is closed, which rolls back whatever did not commit.
                await tx.DisposeAsync();
                db.ChangeTracker.Clear();
                bool saved;
                try
                {
                    saved = await db.Orders.AsNoTracking().AnyAsync(o => o.Id == order.Id, CancellationToken.None);
                }
                catch (Exception lookup)
                {
                    // Unknown either way, so the payment is left to end on its own. Polling ends a Pending order it finds.
                    log.LogError(lookup, "The commit of order {Reference} failed and the order could not be looked up, the Vipps payment is left to expire", order.Reference);
                    return PaymentNotSaved();
                }
                if (!saved) return await PaymentNotSavedAsync(vipps, order, payment, log, ex);
                log.LogWarning(ex, "The commit of order {Reference} reported a failure, but the order was saved", order.Reference);
            }
            return TypedResults.Ok(new CheckoutResponse(payment.RedirectUrl, order.PublicToken));
        }

        /// <summary>
        /// The order and the hold are gone with the rollback, so the payment Vipps made belongs to no order. It is
        /// cancelled, and the buyer can check out again with a new order.
        /// </summary>
        private static async Task<IResult> PaymentNotSavedAsync(IVippsClient vipps, Order order, VippsCreatePaymentResponse payment, ILogger log, Exception ex)
        {
            log.LogError(ex, "The order {Reference} could not be saved after Vipps made its payment, the payment is cancelled", order.Reference);
            await CancelUnsavedPaymentAsync(vipps, order.Reference, payment.IsTest, log);
            return PaymentNotSaved();
        }

        /// <summary>
        /// Cancels a Vipps payment the shop could not save. The buyer never got its link, so it is still CREATED and
        /// cancelling ends it as TERMINATED. A failure is only logged, since an unused payment also expires on its own.
        /// </summary>
        internal static async Task CancelUnsavedPaymentAsync(IVippsClient vipps, string reference, bool isTest, ILogger log)
        {
            try
            {
                await vipps.CancelPaymentAsync(reference, $"cancel-{reference}", isTest, CancellationToken.None);
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Vipps payment {VippsReference} was not saved and could not be cancelled, it expires unused", reference);
            }
        }

        /// <summary>
        /// The shop could not save the payment Vipps made. Nothing was charged, since the buyer never got its link, whether
        /// or not cancelling it worked.
        /// </summary>
        internal static IResult PaymentNotSaved() =>
            ShopProblems.Code(StatusCodes.Status500InternalServerError, "paymentNotSaved",
                "The payment could not be saved. Nothing was charged. Try again.");

        /// <summary>The order number, also the Vipps reference and idempotency key, <c>AID-000042-1A2B3C4D</c>.</summary>
        public static string NewReference(int orderId) =>
            $"AID-{orderId:D6}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(4))}";

        /// <summary>The buyer's secret for the order status page, 32 lowercase hex characters.</summary>
        public static string NewToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

        private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

        private static IResult BuildUnavailable() =>
            ShopProblems.Code(StatusCodes.Status409Conflict, "buildUnavailable", "The computer is no longer available.");

        private static bool IsLockTimeout(Exception ex) =>
            ex is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable }
            || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable };

        private static Order NewOrder(CheckoutRequest req, string locale, string phone, PcBuild build, DeliveryOption delivery)
        {
            var withAddress = delivery.Method is DeliveryMethod.Shipping or DeliveryMethod.HomeDelivery;
            var buildPrice = build.PriceNok!.Value * 100;
            var deliveryPrice = delivery.PriceNok * 100;

            var placeholder = $"pending-{Guid.NewGuid():N}";
            return new Order
            {
                Reference = placeholder,
                VippsReference = placeholder,
                PublicToken = NewToken(),
                Status = OrderStatus.Pending,
                Locale = locale,
                BuyerName = req.Name.Trim(),
                BuyerEmail = req.Email.Trim(),
                BuyerPhone = phone,
                StreetAddress = withAddress ? req.StreetAddress?.Trim() : null,
                PostalCode = withAddress ? req.PostalCode?.Trim() : null,
                City = withAddress ? req.City?.Trim() : null,
                DeliveryMethod = delivery.Method,
                DeliveryLabel = locale == "en" ? delivery.LabelEn : delivery.LabelNo,
                DeliveryPriceInOre = deliveryPrice,
                WithinDistanceConfirmed = delivery.Method == DeliveryMethod.HomeDelivery && req.WithinDistance,
                PickupNote = delivery.Method == DeliveryMethod.Pickup && !string.IsNullOrWhiteSpace(req.PickupNote) ? req.PickupNote.Trim() : null,
                PcBuildId = build.Id,
                BuildTitle = BuildMapping.PickTranslation(build, locale)?.Title ?? build.Slug,
                BuildSlug = build.Slug,
                BuildPriceInOre = buildPrice,
                TotalInOre = buildPrice + deliveryPrice,
                TermsAcceptedAt = DateTime.UtcNow
            };
        }

        /// <summary>
        /// The Vipps payment for the order's current <see cref="Order.VippsReference"/>, with the same amount and receipt
        /// lines for every payment of the order. Vipps sends the buyer back to the order's status page.
        /// </summary>
        public static VippsCreatePaymentRequest PaymentRequest(Order order, IConfiguration config)
        {
            List<VippsReceiptLine> lines =
            [
                new() { Id = $"build-{order.PcBuildId}", Name = order.BuildTitle, UnitPriceInOre = order.BuildPriceInOre, Quantity = 1, TaxRateBasisPoints = order.VatRateBasisPoints }
            ];
            if (order.DeliveryPriceInOre > 0)
                lines.Add(new() { Id = $"delivery-{order.DeliveryMethod}", Name = order.DeliveryLabel, UnitPriceInOre = order.DeliveryPriceInOre, Quantity = 1, TaxRateBasisPoints = order.VatRateBasisPoints });

            return new VippsCreatePaymentRequest
            {
                Reference = order.VippsReference,
                AmountInOre = order.TotalInOre,
                PhoneNumber = order.BuyerPhone,
                ReturnUrl = SiteLinks.ShopReturn(config, order.Locale, order.PublicToken),
                Description = $"Altinnendata {order.Reference}",
                // Buyer details come from the form, so Vipps must not ask for profile sharing.
                Scope = null,
                ReceiptLines = lines
            };
        }

        public class Endpoints : IEndpoint
        {
            public void Map(IEndpointRouteBuilder app)
            {
                app.MapPost("/api/shop/checkout", Handle)
                    .AllowAnonymous()
                    .WithValidation<CheckoutRequest>();
            }
        }
    }
}
