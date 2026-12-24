using System.Data.Common;
using System.Diagnostics;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SjolystInnovation.AppKit.Email;
using SjolystInnovation.AppKit.Pdf;
using SjolystInnovation.AppKit.Vipps;
using altinnendata_api.Features.Shop;
using altinnendata_api.Models;
using altinnendata_api.Models.Admin;
using altinnendata_api.Models.Shop;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The order emails sent in the background: the confirmation, the owner's new order email and the notices.</summary>
[Collection("postgres")]
public class OrderNoticeTests(PostgresDatabase postgres) : TestBase
{
    private const string Buyer = "ola@kunde.no";
    private const string Owner = "shop@altinnendata.no";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly IConfiguration Config = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Site:BaseUrl"] = "https://www.altinnendata.no" })
        .Build();

    private readonly List<EmailMessage> _sent = [];
    private readonly SlowPdf _pdf = new();
    private Func<EmailMessage, EmailResult> _brevo = _ => new EmailResult(true, "id");
    private TimeSpan _brevoDelay = TimeSpan.Zero;
    private readonly ListLogger<OrderNoticeWorker> _workerLog = new();

    /// <summary>A renderer that waits for <see cref="Release"/> when <see cref="Hold"/> is set, as a slow Chromium does.</summary>
    private sealed class SlowPdf : IPdfRenderer
    {
        public bool Hold { get; set; }
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<byte[]> RenderAsync(string html, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            if (Hold) await Release.Task.WaitAsync(cancellationToken);
            return Encoding.UTF8.GetBytes("%PDF-1.7 " + html.Length);
        }
    }

    private IEmailSender Email()
    {
        var email = new Mock<IEmailSender>();
        email.Setup(e => e.SendAsync(It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()))
            .Returns<EmailMessage, CancellationToken>(async (m, _) =>
            {
                if (_brevoDelay > TimeSpan.Zero) await Task.Delay(_brevoDelay);
                lock (_sent) _sent.Add(m);
                return _brevo(m);
            });
        return email.Object;
    }

    private OrderNoticeWorker Worker(ApplicationDbContext db)
    {
        var email = Email();
        return new OrderNoticeWorker(db,
            new OrderConfirmation(db, email, _pdf, Config, NullLogger<OrderConfirmation>.Instance),
            new OrderNoticeSender(db, email, Config, NullLogger<OrderNoticeSender>.Instance), _workerLog);
    }

    private OrderNoticeSender Sender(ApplicationDbContext db) => new(db, Email(), Config, NullLogger<OrderNoticeSender>.Instance);

    /// <summary>Fails the first command it sees once armed, as a dropped database connection does.</summary>
    private sealed class FailOnce : DbCommandInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Armed)
            {
                Armed = false;
                throw new InvalidOperationException("the database connection dropped");
            }
            return ValueTask.FromResult(result);
        }
    }

    private List<EmailMessage> Sent(string to)
    {
        lock (_sent) return _sent.Where(m => m.To == to).ToList();
    }

    private static async Task<int> SeedAsync(ApplicationDbContext db, OrderStatus status = OrderStatus.Reserved, Action<Order>? edit = null)
    {
        if (!await db.AppSettings.AnyAsync(Ct))
            db.AppSettings.Add(new AppSettings { ContactRecipientEmail = Owner });
        var reference = $"AID-{Random.Shared.Next(1, 999999):D6}-NOTICE01";
        var order = new Order
        {
            Reference = reference, VippsReference = reference,
            PublicToken = Guid.NewGuid().ToString("N"),
            Status = status,
            Locale = "no",
            BuyerName = "Ola Nordmann",
            BuyerEmail = Buyer,
            BuyerPhone = "4791234567",
            DeliveryMethod = DeliveryMethod.Pickup,
            DeliveryLabel = "Henting",
            BuildTitle = "Gaming-PC",
            BuildSlug = "gaming-pc",
            BuildPriceInOre = 1_299_000,
            TotalInOre = 1_299_000,
            IsTest = true,
            TermsAcceptedAt = DateTime.UtcNow,
            TermsTitle = "Vilkår",
            TermsMarkdown = "## Kjøp",
            TermsLocale = "no",
            CreatedAt = DateTime.UtcNow,
        };
        edit?.Invoke(order);
        db.Orders.Add(order);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        return order.Id;
    }

    private static async Task AddNoticeAsync(ApplicationDbContext db, int orderId, OrderNoticeKind kind, DateTime createdAt,
        int? amount = null, string? vippsEvent = null)
    {
        db.OrderNotices.Add(new OrderNotice { OrderId = orderId, Kind = kind, AmountInOre = amount, VippsEvent = vippsEvent, CreatedAt = createdAt });
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
    }

    private async Task<Order> OrderAsync(ApplicationDbContext existing, int id)
    {
        await using var fresh = postgres.NewContextOn(existing);
        return await fresh.Orders.AsNoTracking().SingleAsync(o => o.Id == id, Ct);
    }

    private async Task<List<OrderNotice>> NoticesAsync(ApplicationDbContext existing, int orderId)
    {
        await using var fresh = postgres.NewContextOn(existing);
        return await fresh.OrderNotices.AsNoTracking().Where(n => n.OrderId == orderId).OrderBy(n => n.Id).ToListAsync(Ct);
    }

    private async Task WaitForEmailsAsync(int count, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            lock (_sent)
                if (_sent.Count >= count) return;
            if (watch.Elapsed > timeout) Assert.Fail($"Only {_sent.Count} of {count} emails were sent within {timeout}");
            await Task.Delay(20, Ct);
        }
    }

    [Fact]
    public async Task AReservingWebhook_AnswersWhileThePdfStillRenders_AndTheWorkerThenSendsBothEmailsOnce()
    {
        await using var db = await postgres.NewContextAsync();
        var reference = "AID-000001-WEBHOOK1";
        var orderId = await SeedAsync(db, OrderStatus.Pending, o => { o.Reference = reference; o.VippsReference = reference; });
        _pdf.Hold = true;

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(o => o.UseNpgsql(db.Database.GetConnectionString()));
        services.AddSingleton(Config);
        services.AddSingleton(Email());
        services.AddSingleton<IPdfRenderer>(_pdf);
        services.AddScoped<OrderConfirmation>();
        services.AddScoped<OrderNoticeSender>();
        services.AddScoped<OrderNoticeWorker>();
        services.AddSingleton<OrderNoticeQueue>();
        await using var provider = services.BuildServiceProvider();
        var queue = provider.GetRequiredService<OrderNoticeQueue>();
        var service = new OrderNoticeService(provider.GetRequiredService<IServiceScopeFactory>(), queue, TimeProvider.System, Config,
            NullLogger<OrderNoticeService>.Instance);
        await service.StartAsync(Ct);
        try
        {
            var delivery = new VippsWebhookDelivery<VippsPaymentEvent>
            {
                Event = new VippsPaymentEvent
                {
                    Msn = "1", Reference = reference, PspReference = "psp-1", Name = "AUTHORIZED",
                    Amount = new VippsWebhookAmount { Value = 1_299_000, Currency = "NOK" },
                    Timestamp = DateTimeOffset.UtcNow, CaptureGuaranteedUntil = DateTimeOffset.UtcNow.AddDays(7), Success = true
                },
                IsTest = true, EventKey = "event-1", Slot = ShopVipps.Slot
            };

            // As the library endpoint does it: handle, save with the processed marker, then the after-commit step.
            async Task DeliverAsync()
            {
                await using var hook = postgres.NewContextOn(db);
                var outcome = await new ShopWebhookHandler(hook, Mock.Of<IVippsClient>(), queue, NullLogger<ShopWebhookHandler>.Instance)
                    .HandleAsync(delivery, Ct);
                hook.ProcessedWebhookEvents.Add(new VippsProcessedWebhookEvent { Id = delivery.EventKey, Source = delivery.Slot, ProcessedAt = DateTime.UtcNow });
                await hook.SaveChangesAsync(Ct);
                await outcome.AfterCommit!(Ct);
            }

            // The render is held until the test lets it go, so a webhook that waited for it would not answer at all.
            await DeliverAsync().WaitAsync(TimeSpan.FromSeconds(5), Ct);

            await _pdf.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Equal(OrderStatus.Reserved, (await OrderAsync(db, orderId)).Status);
            Assert.Empty(Sent(Buyer));

            _pdf.Release.SetResult();
            await WaitForEmailsAsync(2, TimeSpan.FromSeconds(10));
            await Task.Delay(200, Ct);

            Assert.Single(Sent(Buyer));
            Assert.Single(Sent(Owner));
            var order = await OrderAsync(db, orderId);
            Assert.NotNull(order.ConfirmationSentAt);
            Assert.NotNull(order.OwnerNotifiedAt);
        }
        finally
        {
            _pdf.Release.TrySetResult();
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task TheWorker_SendsTheConfirmationAndTheOwnerEmailOnce_HoweverOftenItRuns()
    {
        await using var db = await postgres.NewContextAsync();
        var id = await SeedAsync(db);
        var now = DateTime.UtcNow;

        Assert.Equal(2, await Worker(db).SendForOrderAsync(id, now, Ct));
        Assert.Equal(0, await Worker(db).SendForOrderAsync(id, now, Ct));
        Assert.Equal(0, await Worker(db).SweepAsync(now.AddDays(1), Ct));

        Assert.Equal(2, Assert.Single(Sent(Buyer)).Attachments.Count);
        Assert.Equal("Ny ordre " + (await OrderAsync(db, id)).Reference + ": Gaming-PC", Assert.Single(Sent(Owner)).Subject);
        var order = await OrderAsync(db, id);
        Assert.Equal((1, 1), (order.ConfirmationAttempts, order.OwnerNotifyAttempts));
        Assert.NotNull(order.OwnerNotifiedAt);
    }

    [Fact]
    public async Task TwoWorkers_OnTheSameOrder_SendEveryEmailOnce()
    {
        await using var db = await postgres.NewContextAsync();
        var id = await SeedAsync(db, OrderStatus.Paid);
        await AddNoticeAsync(db, id, OrderNoticeKind.BuyerRefunded, DateTime.UtcNow, amount: 300_000);
        await using var other = postgres.NewContextOn(db);
        // A slow Brevo, so both workers have read the order before either has marked an email sent.
        _brevoDelay = TimeSpan.FromMilliseconds(300);
        var now = DateTime.UtcNow;

        var sent = await Task.WhenAll(Worker(db).SendForOrderAsync(id, now, Ct), Worker(other).SendForOrderAsync(id, now, Ct));

        Assert.Equal(3, sent.Sum());
        Assert.Single(Sent(Buyer), m => m.Subject.StartsWith("Ordrebekreftelse"));
        Assert.Single(Sent(Buyer), m => m.Subject.StartsWith("Vi har betalt tilbake"));
        Assert.Single(Sent(Owner));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoWorkers_ReachingTheSameEmailAtOnce_SendItOnce(bool ownerEmail)
    {
        await using var db = await postgres.NewContextAsync();
        // Only the one email is left, so both workers try to claim it at the same moment.
        var id = await SeedAsync(db, ownerEmail ? OrderStatus.Reserved : OrderStatus.Cancelled, o => o.ConfirmationSentAt = DateTime.UtcNow);
        if (!ownerEmail) await AddNoticeAsync(db, id, OrderNoticeKind.BuyerCancelled, DateTime.UtcNow);
        await using var other = postgres.NewContextOn(db);
        _brevoDelay = TimeSpan.FromMilliseconds(300);
        var now = DateTime.UtcNow;

        var sent = await Task.WhenAll(Worker(db).SendForOrderAsync(id, now, Ct), Worker(other).SendForOrderAsync(id, now, Ct));

        Assert.Equal(1, sent.Sum());
        Assert.Single(_sent);
        if (ownerEmail) Assert.Equal(1, (await OrderAsync(db, id)).OwnerNotifyAttempts);
        else Assert.Equal(1, Assert.Single(await NoticesAsync(db, id)).Attempts);
    }

    [Fact]
    public async Task TheSweep_RecoversEmailsACrashLeftBehind_AndSendsThemOnce()
    {
        await using var db = await postgres.NewContextAsync();
        var now = DateTime.UtcNow;
        // Saved, then the process died before the nudge was handled.
        var unsent = await SeedAsync(db, edit: o => o.CreatedAt = now.AddMinutes(-6));
        await AddNoticeAsync(db, unsent, OrderNoticeKind.BuyerCancelled, now.AddMinutes(-6));
        // Claimed, then the process died while the PDFs rendered.
        var claimed = await SeedAsync(db, edit: o =>
        {
            o.CreatedAt = now.AddMinutes(-20);
            o.ConfirmationAttempts = 1; o.ConfirmationAttemptedAt = now.AddMinutes(-6);
            o.OwnerNotifyAttempts = 1; o.OwnerNotifyAttemptedAt = now.AddMinutes(-6);
        });
        // Saved a minute ago: its nudge may still be on its way, so the sweep leaves it.
        var recent = await SeedAsync(db, OrderStatus.Paid, o => { o.CreatedAt = now.AddMinutes(-1); o.ConfirmationSentAt = now; o.OwnerNotifiedAt = now; });
        await AddNoticeAsync(db, recent, OrderNoticeKind.BuyerRefunded, now.AddMinutes(-1), amount: 100);

        Assert.Equal(5, await Worker(db).SweepAsync(now, Ct));
        Assert.Equal(0, await Worker(db).SweepAsync(now, Ct));

        Assert.Equal(3, Sent(Buyer).Count);
        Assert.Equal(2, Sent(Owner).Count);
        Assert.NotNull(Assert.Single(await NoticesAsync(db, unsent)).SentAt);
        Assert.Null(Assert.Single(await NoticesAsync(db, recent)).SentAt);
        Assert.Equal(2, (await OrderAsync(db, claimed)).ConfirmationAttempts);

        Assert.Equal(1, await Worker(db).SweepAsync(now.AddMinutes(5), Ct));
    }

    [Fact]
    public async Task TheNotices_SendTheirEmails_InTheOrderTheyWereSaved()
    {
        await using var db = await postgres.NewContextAsync();
        var id = await SeedAsync(db, OrderStatus.Cancelled, o => o.ReservationEndedAt = DateTime.UtcNow);
        var reference = (await OrderAsync(db, id)).Reference;
        await AddNoticeAsync(db, id, OrderNoticeKind.OwnerReservationEnded, DateTime.UtcNow, vippsEvent: "EXPIRED");
        await AddNoticeAsync(db, id, OrderNoticeKind.BuyerReservationEnded, DateTime.UtcNow);
        await AddNoticeAsync(db, id, OrderNoticeKind.BuyerCancelled, DateTime.UtcNow);
        await AddNoticeAsync(db, id, OrderNoticeKind.BuyerRefunded, DateTime.UtcNow, amount: 300_000);

        Assert.Equal(4, await Worker(db).SendForOrderAsync(id, DateTime.UtcNow, Ct));

        Assert.Equal([Owner, Buyer, Buyer, Buyer], _sent.Select(m => m.To));
        Assert.Contains("(EXPIRED)", _sent[0].HtmlBody);
        Assert.Equal($"Reservasjonen i Vipps for ordre {reference} er opphevet", _sent[1].Subject);
        Assert.Equal($"Ordre {reference} er kansellert", _sent[2].Subject);
        Assert.StartsWith("Vi har betalt tilbake 3", _sent[3].Subject);
        Assert.All(await NoticesAsync(db, id), n => Assert.NotNull(n.SentAt));
    }

    [Fact]
    public async Task ANoticeBrevoRefuses_IsTriedAgainAfterTheBackoff()
    {
        await using var db = await postgres.NewContextAsync();
        var id = await SeedAsync(db, OrderStatus.Cancelled);
        await AddNoticeAsync(db, id, OrderNoticeKind.BuyerCancelled, DateTime.UtcNow);
        _brevo = _ => new EmailResult(false, Error: "blocked");
        var now = DateTime.UtcNow;

        Assert.Equal(0, await Worker(db).SendForOrderAsync(id, now, Ct));
        var notice = Assert.Single(await NoticesAsync(db, id));
        Assert.Equal(1, notice.Attempts);
        Assert.Null(notice.SentAt);

        _brevo = _ => new EmailResult(true);
        Assert.Equal(0, await Worker(db).SweepAsync(now.AddMinutes(4), Ct));
        Assert.Equal(1, await Worker(db).SweepAsync(now.AddMinutes(6), Ct));
        Assert.NotNull(Assert.Single(await NoticesAsync(db, id)).SentAt);
    }

    [Fact]
    public async Task AnAnonymisedOrder_GetsNoEmail()
    {
        await using var db = await postgres.NewContextAsync();
        var id = await SeedAsync(db, edit: o => { o.AnonymisedAt = DateTime.UtcNow; o.CreatedAt = DateTime.UtcNow.AddDays(-1); });
        await AddNoticeAsync(db, id, OrderNoticeKind.BuyerRefunded, DateTime.UtcNow.AddDays(-1), amount: 100);

        Assert.Equal(0, await Worker(db).SendForOrderAsync(id, DateTime.UtcNow, Ct));
        Assert.Equal(0, await Worker(db).SweepAsync(DateTime.UtcNow, Ct));

        Assert.Empty(_sent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AClaim_LeavesAnOrderTheAdminCancelledAfterItWasRead(bool ownerEmail)
    {
        await using var db = await postgres.NewContextAsync();
        var id = await SeedAsync(db, OrderStatus.Cancelled);

        var claimed = ownerEmail
            ? await Sender(db).TrySendOwnerNewOrderAsync(id, 0, Ct)
            : await new OrderConfirmation(db, Email(), _pdf, Config, NullLogger<OrderConfirmation>.Instance).TrySendAsync(id, 0, Ct);

        Assert.False(claimed);
        Assert.Empty(_sent);
        var order = await OrderAsync(db, id);
        Assert.Equal((0, 0), (order.ConfirmationAttempts, order.OwnerNotifyAttempts));
    }

    [Fact]
    public async Task AnEmailThatUsesAllItsTries_TellsTheOwnerOnce()
    {
        await using var db = await postgres.NewContextAsync();
        var now = DateTime.UtcNow;
        const int last = OrderConfirmation.MaxAttempts - 1;
        var id = await SeedAsync(db, OrderStatus.Paid, o =>
        {
            o.ConfirmationAttempts = last; o.ConfirmationAttemptedAt = now.AddDays(-1); o.OwnerNotifiedAt = now;
        });
        db.OrderNotices.Add(new OrderNotice { OrderId = id, Kind = OrderNoticeKind.BuyerRefunded, AmountInOre = 100, Attempts = last, AttemptedAt = now.AddDays(-1) });
        await db.SaveChangesAsync(Ct);
        var reference = (await OrderAsync(db, id)).Reference;
        _brevo = m => new EmailResult(m.To != Buyer, Error: "blocked");

        Assert.Equal(0, await Worker(db).SweepAsync(now, Ct));
        Assert.Equal(2, await Worker(db).SweepAsync(now.AddMinutes(6), Ct));
        Assert.Equal(0, await Worker(db).SweepAsync(now.AddDays(1), Ct));

        Assert.Equal(
            [$"Ordre {reference}: beskjeden om tilbakebetaling ble ikke sendt", $"Ordre {reference}: ordrebekreftelsen ble ikke sendt"],
            Sent(Owner).Select(m => m.Subject).Order());
        Assert.Equal(2, (await NoticesAsync(db, id)).Count(n => n.Kind == OrderNoticeKind.OwnerEmailNotSent && n.SentAt != null));
        Assert.Equal(2, Sent(Buyer).Count);
    }

    [Fact]
    public async Task AConfirmationThatGivesUpAgainAfterAPaymentLink_TellsTheOwnerAgain()
    {
        await using var db = await postgres.NewContextAsync();
        var now = DateTime.UtcNow;
        const int last = OrderConfirmation.MaxAttempts - 1;
        var id = await SeedAsync(db, edit: o => { o.ConfirmationAttempts = last; o.ConfirmationAttemptedAt = now.AddDays(-1); o.OwnerNotifiedAt = now; });
        _brevo = m => new EmailResult(m.To != Buyer, Error: "blocked");
        await Worker(db).SweepAsync(now, Ct);

        // The reservation ended, and the buyer paid again through the payment link. Its confirmation gives up too.
        await using (var link = postgres.NewContextOn(db))
        {
            var order = await link.Orders.SingleAsync(o => o.Id == id, Ct);
            PaymentLink.Authorized(order, now);
            order.ConfirmationAttempts = last;
            order.ConfirmationAttemptedAt = now.AddDays(-1);
            order.OwnerNotifiedAt = now;
            await link.SaveChangesAsync(Ct);
        }
        await Worker(db).SweepAsync(now.AddMinutes(1), Ct);
        await Worker(db).SweepAsync(now.AddMinutes(10), Ct);

        Assert.Equal(2, Sent(Owner).Count(m => m.Subject.EndsWith("ordrebekreftelsen ble ikke sendt")));
    }

    [Fact]
    public async Task WithoutAnOwnerAddress_TheOwnerEmailsWaitWithoutUsingTries()
    {
        await using var db = await postgres.NewContextAsync();
        var id = await SeedAsync(db);
        await AddNoticeAsync(db, id, OrderNoticeKind.OwnerReservationEnded, DateTime.UtcNow, vippsEvent: "EXPIRED");
        await db.AppSettings.ExecuteUpdateAsync(s => s.SetProperty(a => a.ContactRecipientEmail, ""), Ct);

        Assert.Equal(1, await Worker(db).SendForOrderAsync(id, DateTime.UtcNow, Ct));

        Assert.Single(Sent(Buyer));
        Assert.Equal(0, (await OrderAsync(db, id)).OwnerNotifyAttempts);
        Assert.Equal(0, Assert.Single(await NoticesAsync(db, id)).Attempts);
        Assert.Single(_workerLog.Entries, e => e.Level == LogLevel.Warning);

        await db.AppSettings.ExecuteUpdateAsync(s => s.SetProperty(a => a.ContactRecipientEmail, Owner), Ct);
        Assert.Equal(2, await Worker(db).SendForOrderAsync(id, DateTime.UtcNow, Ct));
        Assert.Equal(2, Sent(Owner).Count);
    }

    [Fact]
    public async Task AJobThatThrows_IsLogged_AndTheNextSweepStillSends()
    {
        await using var db = await postgres.NewContextAsync();
        await SeedAsync(db, edit: o => o.CreatedAt = DateTime.UtcNow.AddHours(-1));
        var failOnce = new FailOnce { Armed = true };
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Site:BaseUrl"] = "https://www.altinnendata.no",
                [OrderNoticeService.SweepIntervalKey] = "00:00:01"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(o => o.UseNpgsql(db.Database.GetConnectionString()).AddInterceptors(failOnce));
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton(Email());
        services.AddSingleton<IPdfRenderer>(_pdf);
        services.AddScoped<OrderConfirmation>();
        services.AddScoped<OrderNoticeSender>();
        services.AddScoped<OrderNoticeWorker>();
        await using var provider = services.BuildServiceProvider();
        var log = new ListLogger<OrderNoticeService>();
        var service = new OrderNoticeService(provider.GetRequiredService<IServiceScopeFactory>(), new OrderNoticeQueue(), TimeProvider.System, config, log);

        await service.StartAsync(Ct);
        try
        {
            await WaitForEmailsAsync(2, TimeSpan.FromSeconds(15));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }

        Assert.False(failOnce.Armed);
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("sweep"));
        Assert.Single(Sent(Buyer));
        Assert.Single(Sent(Owner));
    }

    [Fact]
    public async Task TheMigration_MarksTheOwnerEmailSent_ForEveryOrderPastPending()
    {
        await using var db = await postgres.NewContextAsync();
        var reserved = await SeedAsync(db);
        var refunded = await SeedAsync(db, OrderStatus.Refunded);
        var pending = await SeedAsync(db, OrderStatus.Pending);
        // Used the 8 tries a confirmation had before.
        var givenUp = await SeedAsync(db, OrderStatus.Paid, o => o.ConfirmationAttempts = 8);

        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261223140312_TrackPageSectionImages", Ct);
        await migrator.MigrateAsync(cancellationToken: Ct);

        Assert.NotNull((await OrderAsync(db, reserved)).OwnerNotifiedAt);
        Assert.NotNull((await OrderAsync(db, refunded)).OwnerNotifiedAt);
        Assert.Null((await OrderAsync(db, pending)).OwnerNotifiedAt);
        Assert.Equal(OrderConfirmation.MaxAttempts, (await OrderAsync(db, givenUp)).ConfirmationAttempts);
        var notice = Assert.Single(await NoticesAsync(db, givenUp));
        Assert.Equal((OrderNoticeKind.OwnerEmailNotSent, "Confirmation:0"), (notice.Kind, notice.GaveUpOn));
        Assert.NotNull(notice.SentAt);
        Assert.Equal(1, await Worker(db).SweepAsync(DateTime.UtcNow.AddHours(1), Ct));
        Assert.Empty(Sent(Owner));
    }
}
