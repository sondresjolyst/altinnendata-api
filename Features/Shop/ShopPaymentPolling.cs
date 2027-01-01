using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.Vipps;
using altinnendata_api.Infrastructure;
using altinnendata_api.Models;
using altinnendata_api.Models.Shop;

namespace altinnendata_api.Features.Shop
{
    /// <summary>
    /// The fallback Vipps asks for when a webhook is lost: reads the payment of every open order from Vipps and applies
    /// what it shows through <see cref="ShopWebhookHandler.ApplyAsync"/>, with the same transitions, holds and emails.
    /// Open means Reserved, or Pending for longer than <see cref="PendingAfter"/> since the current Vipps payment started,
    /// so a buyer still in Vipps is left alone. It also tells the owner once when a payment link ran out unpaid.
    /// A webhook for the same change at the same time is safe: the order's xmin lets only one save win, and only the
    /// side that saves sends the email.
    /// </summary>
    public class ShopPaymentPolling(
        ApplicationDbContext db,
        IVippsClient vipps,
        ShopWebhookHandler handler,
        IOrderNotifier notifier,
        ILogger<ShopPaymentPolling> log)
    {
        public static readonly TimeSpan PendingAfter = TimeSpan.FromMinutes(15);

        /// <summary>The most orders one run reads from Vipps. The next run goes on after the last one.</summary>
        public const int BatchSize = 25;

        /// <summary>The ePayment error code for a reference that does not exist for the merchant serial number asked with.</summary>
        public const string ReferenceNotFound = "5090";

        /// <summary>
        /// The most Pending orders one run ends on <see cref="ReferenceNotFound"/>. When more answer it, the merchant
        /// serial number or keys are more likely wrong than the payments missing, so the run ends none of them.
        /// </summary>
        public const int MostUnknownPerRun = 3;

        private readonly List<(int OrderId, string VippsReference)> _unknown = [];

        /// <summary>
        /// Checks one batch of open orders with an id above <paramref name="afterId"/>, oldest first. Returns the id of
        /// the last order checked, or 0 when the batch reached the end, so the next run starts from the beginning.
        /// A Vipps failure other than a refusal for one payment ends the run, and the next run tries again.
        /// Pending orders whose payment reference does not exist for the merchant are ended only after the whole batch
        /// is read, see <see cref="EndUnknownAsync"/>.
        /// </summary>
        public async Task<int> RunAsync(int afterId, DateTime now, CancellationToken ct)
        {
            _unknown.Clear();
            var pendingBefore = now - PendingAfter;
            var ids = await db.Orders.AsNoTracking()
                .Where(o => o.Id > afterId
                    && (o.Status == OrderStatus.Reserved
                        || (o.Status == OrderStatus.Pending && o.CreatedAt < pendingBefore
                            && !db.OrderPayments.Any(p => p.VippsReference == o.VippsReference && p.CreatedAt >= pendingBefore))))
                .OrderBy(o => o.Id)
                .Select(o => o.Id)
                .Take(BatchSize)
                .ToListAsync(ct);

            foreach (var id in ids)
            {
                // The orders kept for EndUnknownAsync are left Pending, since the batch was not read in full.
                if (!await CheckAsync(id, ct)) return id - 1;
            }
            await EndUnknownAsync(ct);
            return ids.Count < BatchSize ? 0 : ids[^1];
        }

        /// <summary>
        /// Closes every payment link that ran out at <paramref name="now"/> without a payment and tells the owner, once
        /// per link, while the order still holds its build. An order still Pending is left until its payment ends.
        /// Returns how many links were closed.
        /// </summary>
        public async Task<int> CloseExpiredLinksAsync(DateTime now, CancellationToken ct)
        {
            var ids = await ExpiredLinks(now)
                .AsNoTracking()
                .OrderBy(o => o.Id)
                .Select(o => o.Id)
                .Take(BatchSize)
                .ToListAsync(ct);

            var closed = 0;
            foreach (var id in ids)
            {
                int changed;
                try
                {
                    // The owner gets one email even when two instances close the link at the same time. A payment the
                    // buyer started or a new link the admin sent meanwhile keeps the link open.
                    changed = await ExpiredLinks(now)
                        .Where(o => o.Id == id)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(o => o.PaymentLinkTokenHash, (string?)null)
                            .SetProperty(o => o.UpdatedAt, DateTime.UtcNow), ct);
                }
                catch (Exception ex) when (DatabaseAbort.Is(ex))
                {
                    log.LogWarning(ex, "Payment polling: the database aborted closing the payment link of order {OrderId}, it is tried again next run", id);
                    continue;
                }
                if (changed != 1) continue;
                closed++;
                var order = await db.Orders.AsNoTracking().FirstAsync(o => o.Id == id, ct);
                if (!await PaymentLink.HoldsBuildAsync(db, order, ct)) continue;

                log.LogWarning("Payment polling: the payment link of order {OrderId} ran out unpaid, the build stays held for the owner to sort out", id);
                try
                {
                    await notifier.PaymentLinkExpiredAsync(id, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    log.LogError(ex, "Payment polling: the email about the expired payment link of order {OrderId} failed", id);
                }
            }
            db.ChangeTracker.Clear();
            return closed;
        }

        private IQueryable<Order> ExpiredLinks(DateTime now) =>
            db.Orders.Where(o => o.PaymentLinkTokenHash != null && o.PaymentLinkUsedAt == null && o.PaymentLinkExpiresAt <= now
                && (o.Status == OrderStatus.Failed || o.Status == OrderStatus.Cancelled));

        /// <summary>Reads one order's payment and applies it. Returns false when Vipps could not be reached.</summary>
        private async Task<bool> CheckAsync(int orderId, CancellationToken ct)
        {
            db.ChangeTracker.Clear();
            var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == orderId, ct);
            if (order is null || order.Status is not (OrderStatus.Pending or OrderStatus.Reserved)) return true;

            VippsPayment payment;
            try
            {
                payment = await vipps.GetPaymentAsync(order.VippsReference, order.IsTest, ct);
            }
            catch (HttpRequestException ex) when (order.Status == OrderStatus.Pending && ex is not VippsAccessTokenException
                && ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                PaymentNotFound(order, ex);
                return true;
            }
            catch (HttpRequestException ex) when (VippsFailures.IsRefusal(ex))
            {
                log.LogWarning(ex, "Payment polling: Vipps refused to show the payment of order {OrderId} with {Status}, it is tried again next run",
                    order.Id, (int)ex.StatusCode!.Value);
                return true;
            }
            catch (Exception ex) when (VippsFailures.IsProviderFailure(ex, ct))
            {
                log.LogWarning(ex, "Payment polling: could not read the payment of order {OrderId} from Vipps, the run stops and the next run tries again", order.Id);
                return false;
            }

            foreach (var change in ChangesOf(order, payment, DateTime.UtcNow))
            {
                if (!await ApplyAsync(order, change, payment, ct)) break;
                if (order.Status is not (OrderStatus.Pending or OrderStatus.Reserved or OrderStatus.Paid)) break;
            }
            return true;
        }

        /// <summary>
        /// Vipps answered 404 for the current payment of a Pending order that has waited longer than
        /// <see cref="PendingAfter"/>. With error code 5090 the reference does not exist for the merchant serial number
        /// the shop asked with, so the order is kept for <see cref="EndUnknownAsync"/>. That happens when the shop
        /// stopped between saving a payment from a link and calling Vipps, but also when the merchant serial number or
        /// keys are wrong. A 404 without that code may come from a wrong Vipps address or a proxy, so the order is left
        /// Pending.
        /// </summary>
        private void PaymentNotFound(Order order, HttpRequestException ex)
        {
            if (!VippsFailures.HasErrorCode(ex, ReferenceNotFound))
            {
                log.LogError(ex, "Payment polling: Vipps answered 404 without error code {ErrorCode} for payment {VippsReference} of order {OrderId}, check the Vipps address. The order is left Pending",
                    ReferenceNotFound, order.VippsReference, order.Id);
                return;
            }
            _unknown.Add((order.Id, order.VippsReference));
        }

        /// <summary>
        /// Ends each Pending order of this run whose payment reference does not exist for the merchant, as if the payment
        /// expired, when there are at most <see cref="MostUnknownPerRun"/> of them. With more, the run ends none and
        /// logs one error, so a wrong merchant serial number or wrong keys never end an order. They are read again
        /// next run. An order that changed since it was read is left alone.
        /// </summary>
        private async Task EndUnknownAsync(CancellationToken ct)
        {
            if (_unknown.Count == 0) return;
            if (_unknown.Count > MostUnknownPerRun)
            {
                log.LogError("Payment polling: Vipps says {Count} payment references do not exist for this merchant, check the Vipps merchant serial number and keys. No order is ended and they are checked again next run",
                    _unknown.Count);
                return;
            }

            foreach (var (id, reference) in _unknown)
            {
                db.ChangeTracker.Clear();
                var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
                // Only while the order still waits on the payment Vipps did not know.
                if (order is not { Status: OrderStatus.Pending } || order.VippsReference != reference) continue;
                log.LogWarning("Payment polling: payment {VippsReference} of Pending order {OrderId} does not exist for this merchant at Vipps, it is ended as expired",
                    order.VippsReference, order.Id);
                var expired = new PaymentChange("EXPIRED", null, DateTime.UtcNow, $"poll:{order.VippsReference}:NOTFOUND", RefundSource.Polling);
                await ApplyAsync(order, expired, null, ct);
            }
            db.ChangeTracker.Clear();
        }

        /// <summary>Applies and saves one change, then nudges its emails. Returns false when nothing more should be applied.</summary>
        private async Task<bool> ApplyAsync(Order order, PaymentChange change, VippsPayment? payment, CancellationToken ct)
        {
            var outcome = await handler.ApplyAsync(order, change, payment, ct);
            if (outcome.Kind != VippsWebhookOutcomeKind.Applied)
            {
                db.ChangeTracker.Clear();
                return false;
            }

            if (!db.ChangeTracker.HasChanges()) return true;
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (DatabaseAbort.IsConflictOrAbort(ex))
            {
                // A webhook or an admin changed the order or its build meanwhile, or Postgres aborted the save. Whoever
                // saved nudges the emails, and the next run reads the order again.
                if (DatabaseAbort.Is(ex))
                    log.LogWarning(ex, "Payment polling: the database aborted saving {Name} on order {OrderId}, it is checked again next run", change.Name, order.Id);
                else
                    log.LogInformation("Payment polling: order {OrderId} changed while {Name} was applied, it is checked again next run", order.Id, change.Name);
                db.ChangeTracker.Clear();
                return false;
            }

            log.LogWarning("Payment polling: applied {Name} to order {OrderId} from the payment, its webhook did not arrive", change.Name, order.Id);
            if (outcome.AfterCommit is { } afterCommit)
            {
                try
                {
                    await afterCommit(CancellationToken.None);
                }
                catch (Exception ex)
                {
                    log.LogError(ex, "Payment polling: nudging the emails after {Name} on order {OrderId} failed, the sweep sends them", change.Name, order.Id);
                }
            }
            return true;
        }

        /// <summary>
        /// The changes a payment shows, in the order Vipps makes them, as <see cref="VippsPaymentPolling.EventsOf"/>
        /// reads them. Each is marked as found by polling, so a refund it records says so.
        /// </summary>
        public static IReadOnlyList<PaymentChange> ChangesOf(Order order, VippsPayment payment, DateTime now) =>
            VippsPaymentPolling.EventsOf(payment, new DateTimeOffset(now.Ticks, TimeSpan.Zero))
                .Select(e => new PaymentChange(e.Name, e.Amount?.Value, now, $"poll:{order.VippsReference}:{e.Name}:{e.Amount?.Value}", RefundSource.Polling))
                .ToList();
    }

    /// <summary>Runs <see cref="ShopPaymentPolling"/> every <see cref="Interval"/>, after a first wait of the same length.</summary>
    public sealed class ShopPaymentPollingService(
        IServiceScopeFactory scopes,
        TimeProvider time,
        ILogger<ShopPaymentPollingService> log) : BackgroundService
    {
        public static readonly TimeSpan Interval = TimeSpan.FromMinutes(3);

        private int _afterId;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(Interval, time);
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await RunOnceAsync(stoppingToken);
        }

        /// <summary>One run. A failure is logged and the next run tries again.</summary>
        public async Task RunOnceAsync(CancellationToken ct)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var polling = scope.ServiceProvider.GetRequiredService<ShopPaymentPolling>();
                var now = time.GetUtcNow().UtcDateTime;
                _afterId = await polling.RunAsync(_afterId, now, ct);
                await polling.CloseExpiredLinksAsync(now, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Payment polling failed, it is tried again in {Minutes} minutes", Interval.TotalMinutes);
            }
        }
    }
}
