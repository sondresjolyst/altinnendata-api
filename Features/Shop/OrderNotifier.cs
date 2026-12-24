using Microsoft.EntityFrameworkCore;
using altinnendata_api.Models;
using altinnendata_api.Models.Admin;
using altinnendata_api.Services;
using SjolystInnovation.AppKit.Email;

namespace altinnendata_api.Features.Shop
{
    public interface IOrderNotifier
    {
        Task OrderShippedAsync(int orderId, CancellationToken ct);

        /// <summary>The admin sent the buyer a new payment link. <paramref name="token"/> is the secret in the link.</summary>
        Task PaymentLinkSentAsync(int orderId, string token, CancellationToken ct);

        /// <summary>The payment link ran out without a payment. Only the owner hears.</summary>
        Task PaymentLinkExpiredAsync(int orderId, CancellationToken ct);
    }

    /// <summary>
    /// Emails the buyer and the owner about the admin's own actions and an expired payment link. A failed send is
    /// logged and never thrown. The emails about payment changes go through <see cref="OrderNoticeService"/>.
    /// </summary>
    public class OrderNotifier(ApplicationDbContext db, IEmailSender email, IConfiguration config, ILogger<OrderNotifier> log) : IOrderNotifier
    {
        public async Task OrderShippedAsync(int orderId, CancellationToken ct)
        {
            var (order, settings) = await LoadAsync(orderId, ct);
            if (order == null) return;

            await SendAsync(OrderEmails.BuyerShipped(order, settings), order, ct);
        }

        public async Task PaymentLinkSentAsync(int orderId, string token, CancellationToken ct)
        {
            var (order, settings) = await LoadAsync(orderId, ct);
            if (order == null) return;

            await SendAsync(OrderEmails.BuyerPaymentLink(order, SiteLinks.ShopPay(config, order.Locale, token), settings), order, ct);
        }

        public async Task PaymentLinkExpiredAsync(int orderId, CancellationToken ct)
        {
            var (order, settings) = await LoadAsync(orderId, ct);
            if (order == null) return;

            await SendAsync(OrderEmails.OwnerPaymentLinkExpired(order, settings, config), order, ct);
        }

        private async Task<(Models.Shop.Order? Order, AppSettings Settings)> LoadAsync(int orderId, CancellationToken ct)
        {
            var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, ct);
            if (order == null)
                log.LogWarning("No order {OrderId} to send an email about", orderId);

            var settings = await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(a => a.Id == 1, ct) ?? new AppSettings();
            return (order, settings);
        }

        private async Task SendAsync(EmailMessage message, Models.Shop.Order order, CancellationToken ct)
        {
            // An anonymised order has no address, and nothing is sent to an empty one.
            if (string.IsNullOrWhiteSpace(message.To))
            {
                log.LogWarning("Did not send {Subject} for order {Reference}, it has no recipient", message.Subject, order.Reference);
                return;
            }

            try
            {
                await email.SendAsync(message, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Could not send {Subject} for order {Reference}", message.Subject, order.Reference);
            }
        }
    }
}
