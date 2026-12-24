using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SjolystInnovation.AppKit.Email;
using altinnendata_api.Models;
using altinnendata_api.Models.Admin;
using altinnendata_api.Models.Shop;

namespace altinnendata_api.Features.Shop
{
    /// <summary>
    /// The orders that have emails waiting. A webhook, the payment polling or an admin action adds an order once its
    /// change is saved, and <see cref="OrderNoticeService"/> sends the emails. A nudge lost to a full queue or a
    /// stopped process is picked up by the sweep.
    /// </summary>
    public sealed class OrderNoticeQueue
    {
        public const int Capacity = 1000;

        private readonly Channel<int> _orders = Channel.CreateBounded<int>(new BoundedChannelOptions(Capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true
        });

        public ChannelReader<int> Reader => _orders.Reader;

        public void Nudge(int orderId) => _orders.Writer.TryWrite(orderId);

        /// <summary>An after-commit step that only nudges, so the webhook answers without waiting for the emails.</summary>
        public Func<CancellationToken, Task> NudgeAfterCommit(int orderId) => _ =>
        {
            Nudge(orderId);
            return Task.CompletedTask;
        };
    }

    /// <summary>
    /// Sends the owner's new order email and the <see cref="OrderNotice"/> emails, once per try. Every try is claimed
    /// first by moving its attempt count on, so two instances or a retry never send the same try twice. An email is
    /// sent again only when the process stops after Brevo accepted it and before it is marked as sent.
    /// </summary>
    public class OrderNoticeSender(ApplicationDbContext db, IEmailSender email, IConfiguration config, ILogger<OrderNoticeSender> log)
    {
        /// <summary>
        /// Tries once to send the owner's new order email of order <paramref name="orderId"/>, if it is still unsent
        /// and has had <paramref name="attemptsSeen"/> tries. Returns true when Brevo accepted it.
        /// </summary>
        public async Task<bool> TrySendOwnerNewOrderAsync(int orderId, int attemptsSeen, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var claimed = await db.Orders
                .Where(o => o.Id == orderId && o.AnonymisedAt == null && o.OwnerNotifiedAt == null && o.OwnerNotifyAttempts == attemptsSeen
                    && (o.Status == OrderStatus.Reserved || o.Status == OrderStatus.Paid))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.OwnerNotifyAttempts, attemptsSeen + 1)
                    .SetProperty(o => o.OwnerNotifyAttemptedAt, now), ct);
            if (claimed == 0) return false;

            var order = await db.Orders.AsNoTracking().FirstAsync(o => o.Id == orderId, ct);
            var settings = await SettingsAsync(ct);
            if (!await SendAsync(() => OrderEmails.OwnerNewOrder(order, settings, config), order, attemptsSeen + 1, ct)) return false;

            // Brevo has the email, so a stopping host must not lose the record of it.
            await db.Orders.Where(o => o.Id == orderId)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.OwnerNotifiedAt, DateTime.UtcNow), CancellationToken.None);
            return true;
        }

        /// <summary>
        /// Tries once to send notice <paramref name="noticeId"/>, if it is still unsent, its order is not anonymised,
        /// and it has had <paramref name="attemptsSeen"/> tries. Returns true when Brevo accepted it.
        /// </summary>
        public async Task<bool> TrySendNoticeAsync(int noticeId, int attemptsSeen, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var claimed = await db.OrderNotices
                .Where(n => n.Id == noticeId && n.SentAt == null && n.Attempts == attemptsSeen
                    && db.Orders.Any(o => o.Id == n.OrderId && o.AnonymisedAt == null))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(n => n.Attempts, attemptsSeen + 1)
                    .SetProperty(n => n.AttemptedAt, now), ct);
            if (claimed == 0) return false;

            var notice = await db.OrderNotices.AsNoTracking().FirstAsync(n => n.Id == noticeId, ct);
            var order = await db.Orders.AsNoTracking().FirstAsync(o => o.Id == notice.OrderId, ct);
            var settings = await SettingsAsync(ct);
            if (!await SendAsync(() => MessageOf(notice, order, settings), order, attemptsSeen + 1, ct)) return false;

            await db.OrderNotices.Where(n => n.Id == noticeId)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.SentAt, DateTime.UtcNow), CancellationToken.None);
            return true;
        }

        private EmailMessage MessageOf(OrderNotice notice, Order order, AppSettings settings) => notice.Kind switch
        {
            OrderNoticeKind.BuyerCancelled => OrderEmails.BuyerCancelled(order, settings),
            OrderNoticeKind.BuyerRefunded => OrderEmails.BuyerRefunded(order, notice.AmountInOre ?? 0, settings),
            OrderNoticeKind.OwnerReservationEnded => OrderEmails.OwnerReservationEnded(order, notice.VippsEvent ?? "", settings, config),
            OrderNoticeKind.BuyerReservationEnded => OrderEmails.BuyerReservationEnded(order, settings),
            OrderNoticeKind.OwnerEmailNotSent => OrderEmails.OwnerEmailNotSent(order, OrderNotice.KindOfGaveUpOn(notice.GaveUpOn), settings, config),
            _ => throw new InvalidOperationException($"Unknown order notice {notice.Kind}")
        };

        private async Task<AppSettings> SettingsAsync(CancellationToken ct) =>
            await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(a => a.Id == 1, ct) ?? new AppSettings();

        private async Task<bool> SendAsync(Func<EmailMessage> build, Order order, int attempt, CancellationToken ct)
        {
            EmailMessage? message = null;
            try
            {
                message = build();
                if (string.IsNullOrWhiteSpace(message.To))
                {
                    Failed(null, message.Subject, order, attempt, "it has no recipient");
                    return false;
                }

                var result = await email.SendAsync(message, ct);
                if (result.Sent)
                {
                    log.LogInformation("Sent {Subject} for order {OrderId} on try {Attempt}", message.Subject, order.Id, attempt);
                    return true;
                }
                Failed(null, message.Subject, order, attempt, $"Brevo refused it: {result.Error}");
                return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Failed(ex, message?.Subject ?? "an email", order, attempt, "sending failed");
                return false;
            }
        }

        private void Failed(Exception? ex, string subject, Order order, int attempt, string reason)
        {
            if (attempt >= OrderConfirmation.MaxAttempts)
                log.LogError(ex, "{Subject} for order {OrderId} failed on the last try {Attempt}, {Reason}. Send it by hand.",
                    subject, order.Id, attempt, reason);
            else
                log.LogError(ex, "{Subject} for order {OrderId} failed on try {Attempt}, {Reason}. It is retried later.",
                    subject, order.Id, attempt, reason);
        }
    }

    /// <summary>
    /// Finds the emails an order still owes: the buyer's confirmation and the owner's new order email of a reserved
    /// or paid order, and every unsent <see cref="OrderNotice"/>. Anonymised orders are left out. An email that used
    /// all its tries gets an <see cref="OrderNoticeKind.OwnerEmailNotSent"/> notice, so the owner hears about it once.
    /// </summary>
    public class OrderNoticeWorker(ApplicationDbContext db, OrderConfirmation confirmation, OrderNoticeSender sender, ILogger<OrderNoticeWorker> log)
    {
        /// <summary>The longest wait between two tries.</summary>
        public static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(6);

        /// <summary>How long the sweep leaves an email that was never tried, since its nudge may still be on its way.</summary>
        public static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(5);

        /// <summary>
        /// The wait after try <paramref name="attempts"/> before the next one: 5, 10, 20 minutes and so on, at most
        /// <see cref="MaxBackoff"/>. With <see cref="OrderConfirmation.MaxAttempts"/> tries an email is tried for about 7 days.
        /// </summary>
        public static TimeSpan Backoff(int attempts) =>
            TimeSpan.FromMinutes(Math.Min(5 * Math.Pow(2, Math.Min(30, Math.Max(0, attempts - 1))), MaxBackoff.TotalMinutes));

        /// <summary>
        /// An email is due when it was never tried and it was nudged or is older than <see cref="FirstDelay"/>, or
        /// when the backoff after its last try has passed.
        /// </summary>
        public static bool IsDue(int attempts, DateTime? attemptedAt, DateTime createdAt, DateTime now, bool nudged) =>
            attempts == 0 || attemptedAt == null
                ? nudged || createdAt <= now - FirstDelay
                : attemptedAt.Value + Backoff(attempts) <= now;

        /// <summary>Sends what order <paramref name="orderId"/> owes now, after a nudge. Returns how many emails went out.</summary>
        public Task<int> SendForOrderAsync(int orderId, DateTime now, CancellationToken ct) => RunAsync(orderId, now, ct);

        /// <summary>Sends what every order owes and is due. Returns how many emails went out.</summary>
        public Task<int> SweepAsync(DateTime now, CancellationToken ct) => RunAsync(null, now, ct);

        private async Task<int> RunAsync(int? orderId, DateTime now, CancellationToken ct)
        {
            const int max = OrderConfirmation.MaxAttempts;
            var nudged = orderId != null;
            var sent = 0;
            // Without an owner address the owner's emails wait unclaimed, so they keep their tries until one is set.
            var settings = await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(a => a.Id == 1, ct) ?? new AppSettings();
            var hasOwner = !string.IsNullOrWhiteSpace(settings.ContactRecipientEmail);
            var waitingForOwner = false;

            var orders = await db.Orders.AsNoTracking()
                .Where(o => (orderId == null || o.Id == orderId)
                    && (o.Status == OrderStatus.Reserved || o.Status == OrderStatus.Paid) && o.AnonymisedAt == null
                    && ((o.ConfirmationSentAt == null && o.ConfirmationAttempts < max) || (o.OwnerNotifiedAt == null && o.OwnerNotifyAttempts < max)))
                .OrderBy(o => o.Id)
                .Select(o => new
                {
                    o.Id, o.CreatedAt,
                    o.ConfirmationSentAt, o.ConfirmationAttempts, o.ConfirmationAttemptedAt,
                    o.OwnerNotifiedAt, o.OwnerNotifyAttempts, o.OwnerNotifyAttemptedAt
                })
                .ToListAsync(ct);
            foreach (var o in orders)
            {
                // The buyer's confirmation goes first, then the owner hears, as before.
                if (o.ConfirmationSentAt == null && o.ConfirmationAttempts < max
                    && IsDue(o.ConfirmationAttempts, o.ConfirmationAttemptedAt, o.CreatedAt, now, nudged)
                    && await confirmation.TrySendAsync(o.Id, o.ConfirmationAttempts, ct))
                    sent++;
                if (o.OwnerNotifiedAt == null && o.OwnerNotifyAttempts < max && !hasOwner)
                    waitingForOwner = true;
                else if (o.OwnerNotifiedAt == null && o.OwnerNotifyAttempts < max
                    && IsDue(o.OwnerNotifyAttempts, o.OwnerNotifyAttemptedAt, o.CreatedAt, now, nudged)
                    && await sender.TrySendOwnerNewOrderAsync(o.Id, o.OwnerNotifyAttempts, ct))
                    sent++;
            }

            var notices = await db.OrderNotices.AsNoTracking()
                .Where(n => (orderId == null || n.OrderId == orderId) && n.SentAt == null && n.Attempts < max
                    && db.Orders.Any(o => o.Id == n.OrderId && o.AnonymisedAt == null))
                .OrderBy(n => n.Id)
                .Select(n => new { n.Id, n.Kind, n.Attempts, n.AttemptedAt, n.CreatedAt })
                .ToListAsync(ct);
            foreach (var n in notices)
            {
                if (OrderNotice.IsToOwner(n.Kind) && !hasOwner)
                    waitingForOwner = true;
                else if (IsDue(n.Attempts, n.AttemptedAt, n.CreatedAt, now, nudged) && await sender.TrySendNoticeAsync(n.Id, n.Attempts, ct))
                    sent++;
            }
            if (waitingForOwner)
                log.LogWarning("Order emails to the owner wait, since no owner email address is set in the settings");

            await ReportGivenUpAsync(orderId, now, ct);
            return sent;
        }

        /// <summary>
        /// Adds an <see cref="OrderNoticeKind.OwnerEmailNotSent"/> notice for every email that used all its tries and
        /// has none yet. The unique index on <see cref="OrderNotice.GaveUpOn"/> keeps it to one, also with two instances.
        /// </summary>
        private async Task ReportGivenUpAsync(int? orderId, DateTime now, CancellationToken ct)
        {
            const int max = OrderConfirmation.MaxAttempts;
            var givenUp = new List<(int OrderId, string Key)>();

            var orders = await db.Orders.AsNoTracking()
                .Where(o => (orderId == null || o.Id == orderId) && o.AnonymisedAt == null
                    && ((o.ConfirmationSentAt == null && o.ConfirmationAttempts >= max) || (o.OwnerNotifiedAt == null && o.OwnerNotifyAttempts >= max)))
                .Select(o => new
                {
                    o.Id,
                    o.NoticeRound,
                    Confirmation = o.ConfirmationSentAt == null && o.ConfirmationAttempts >= max,
                    Owner = o.OwnerNotifiedAt == null && o.OwnerNotifyAttempts >= max
                })
                .ToListAsync(ct);
            foreach (var o in orders)
            {
                if (o.Confirmation) givenUp.Add((o.Id, OrderNotice.GaveUpOnOrder(OrderNotice.ConfirmationGaveUpOn, o.NoticeRound)));
                if (o.Owner) givenUp.Add((o.Id, OrderNotice.GaveUpOnOrder(OrderNotice.OwnerNewOrderGaveUpOn, o.NoticeRound)));
            }

            var notices = await db.OrderNotices.AsNoTracking()
                .Where(n => (orderId == null || n.OrderId == orderId) && n.SentAt == null && n.Attempts >= max
                    && n.Kind != OrderNoticeKind.OwnerEmailNotSent
                    && db.Orders.Any(o => o.Id == n.OrderId && o.AnonymisedAt == null))
                .Select(n => new { n.Id, n.OrderId, n.Kind })
                .ToListAsync(ct);
            givenUp.AddRange(notices.Select(n => (n.OrderId, OrderNotice.GaveUpOnNotice(n.Kind, n.Id))));
            if (givenUp.Count == 0) return;

            var ids = givenUp.Select(g => g.OrderId).Distinct().ToList();
            var known = (await db.OrderNotices.AsNoTracking()
                    .Where(n => n.Kind == OrderNoticeKind.OwnerEmailNotSent && ids.Contains(n.OrderId))
                    .Select(n => new { n.OrderId, n.GaveUpOn })
                    .ToListAsync(ct))
                .Select(n => (n.OrderId, n.GaveUpOn ?? ""))
                .ToHashSet();
            foreach (var (id, key) in givenUp.Where(g => !known.Contains(g)))
            {
                db.OrderNotices.Add(new OrderNotice { OrderId = id, Kind = OrderNoticeKind.OwnerEmailNotSent, GaveUpOn = key, CreatedAt = now });
                try
                {
                    await db.SaveChangesAsync(ct);
                    log.LogWarning("Order {OrderId}: {GaveUpOn} used all its tries, the owner is told", id, key);
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    // Another instance added it first.
                }
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>
    /// Sends the order emails in the background, with a scope of its own per job and the host's stopping token.
    /// It sends an order's emails as soon as the order is nudged, and sweeps every <see cref="SweepInterval"/> for
    /// emails a lost nudge, a crash or a failed try left behind.
    /// </summary>
    public sealed class OrderNoticeService(
        IServiceScopeFactory scopes,
        OrderNoticeQueue queue,
        TimeProvider time,
        IConfiguration config,
        ILogger<OrderNoticeService> log) : BackgroundService
    {
        /// <summary>The config key of the sweep interval, a TimeSpan such as 00:05:00.</summary>
        public const string SweepIntervalKey = "Shop:NoticeSweepInterval";

        public static readonly TimeSpan DefaultSweepInterval = TimeSpan.FromMinutes(5);

        private TimeSpan SweepInterval => config.GetValue<TimeSpan?>(SweepIntervalKey) is { } interval && interval > TimeSpan.Zero
            ? interval
            : DefaultSweepInterval;

        protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
            Task.WhenAll(NudgesAsync(stoppingToken), SweepsAsync(stoppingToken));

        private async Task NudgesAsync(CancellationToken ct)
        {
            try
            {
                await foreach (var orderId in queue.Reader.ReadAllAsync(ct))
                    await RunAsync(w => w.SendForOrderAsync(orderId, time.GetUtcNow().UtcDateTime, ct), $"the emails of order {orderId}", ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }

        private async Task SweepsAsync(CancellationToken ct)
        {
            // The first sweep waits too, so a fresh start does not race the emails its nudges are sending.
            using var timer = new PeriodicTimer(SweepInterval, time);
            try
            {
                while (await timer.WaitForNextTickAsync(ct))
                    await RunAsync(w => w.SweepAsync(time.GetUtcNow().UtcDateTime, ct), "the order email sweep", ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }

        private async Task RunAsync(Func<OrderNoticeWorker, Task<int>> job, string what, CancellationToken ct)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var sent = await job(scope.ServiceProvider.GetRequiredService<OrderNoticeWorker>());
                if (sent > 0) log.LogInformation("Sent {Count} emails in {What}", sent, what);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                log.LogError(ex, "Sending {What} failed, the sweep tries again", what);
            }
        }
    }
}
