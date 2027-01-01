using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.SiteSettings;
using altinnendata_api.Models.Admin;
using altinnendata_api.Models.Shop;
using SjolystInnovation.AppKit.Auth;
using SjolystInnovation.AppKit.Consent;
using SjolystInnovation.AppKit.Mcp;
using SjolystInnovation.AppKit.Storage.Images;
using SjolystInnovation.AppKit.Vipps;

namespace altinnendata_api.Models
{
    public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
        : IdentityDbContext<User, IdentityRole, string>(options), IAuthDbContext, IVippsWebhookDbContext, IDataProtectionKeyContext
    {
        public DbSet<RefreshToken> RefreshTokens { get; set; }
        public DbSet<AppSettings> AppSettings { get; set; }
        public DbSet<PageSections> PageSections { get; set; }
        public DbSet<PageSectionImage> PageSectionImages { get; set; }
        public DbSet<LegalPage> LegalPages { get; set; }
        public DbSet<PcBuild> PcBuilds { get; set; }
        public DbSet<PcBuildTranslation> PcBuildTranslations { get; set; }
        public DbSet<PcBuildComponent> PcBuildComponents { get; set; }
        public DbSet<PcBuildComponentTranslation> PcBuildComponentTranslations { get; set; }
        public DbSet<PcBuildImage> PcBuildImages { get; set; }
        public DbSet<Article> Articles { get; set; }
        public DbSet<ArticleTranslation> ArticleTranslations { get; set; }
        public DbSet<ArticleImage> ArticleImages { get; set; }
        public DbSet<ContentVersion> ContentVersions { get; set; }
        public DbSet<ContentVersionImage> ContentVersionImages { get; set; }
        public DbSet<ContentSuggestion> ContentSuggestions { get; set; }
        public DbSet<ContentSuggestionImage> ContentSuggestionImages { get; set; }
        public DbSet<ArticleSlugRedirect> ArticleSlugRedirects { get; set; }
        public DbSet<FaqItem> FaqItems { get; set; }
        public DbSet<FaqItemTranslation> FaqItemTranslations { get; set; }
        public DbSet<BuildClass> BuildClasses { get; set; }
        public DbSet<BuildClassTranslation> BuildClassTranslations { get; set; }
        public DbSet<ComponentCondition> ComponentConditions { get; set; }
        public DbSet<ComponentConditionTranslation> ComponentConditionTranslations { get; set; }
        public DbSet<ComponentCategory> ComponentCategories { get; set; }
        public DbSet<ComponentCategoryTranslation> ComponentCategoryTranslations { get; set; }
        public DbSet<ComponentManufacturer> ComponentManufacturers { get; set; }
        public DbSet<ComponentPart> ComponentParts { get; set; }
        public DbSet<ComponentPartTranslation> ComponentPartTranslations { get; set; }
        public DbSet<ContentImage> ContentImages { get; set; }
        public DbSet<ContentImageVariant> ContentImageVariants { get; set; }
        public DbSet<DailyStatSnapshot> DailyStatSnapshots { get; set; }
        public DbSet<ShopSettings> ShopSettings { get; set; }
        public DbSet<DeliveryOption> DeliveryOptions { get; set; }
        public DbSet<Order> Orders { get; set; }
        public DbSet<Enquiry> Enquiries { get; set; }
        public DbSet<OutsideSalesMonth> OutsideSalesMonths { get; set; }
        public DbSet<OrderRefund> OrderRefunds { get; set; }
        public DbSet<OrderNotice> OrderNotices { get; set; }
        public DbSet<OrderPayment> OrderPayments { get; set; }
        public DbSet<VippsProcessedWebhookEvent> ProcessedWebhookEvents { get; set; }
        public DbSet<DataProtectionKey> DataProtectionKeys { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.AddAppKitRefreshTokens<User>();
            modelBuilder.AddAppKitContentImages();
            modelBuilder.UseAppKitMcp();

            modelBuilder.Entity<DailyStatSnapshot>()
                .HasIndex(s => s.Date)
                .IsUnique();

            modelBuilder.AddAppKitLegalPages();
            modelBuilder.AddAppKitConsent();
            modelBuilder.AddAppKitVippsProcessedWebhookEvents();
            modelBuilder.AddAppKitVippsWebhookRegistrations();

            modelBuilder.Entity<ShopSettings>()
                .Property(s => s.Id)
                .ValueGeneratedNever();

            modelBuilder.Entity<ShopSettings>()
                .Property(s => s.BuyButton)
                .HasConversion<string>()
                .HasMaxLength(20);

            modelBuilder.Entity<ShopSettings>()
                .Property(s => s.MetaPixelId)
                .HasMaxLength(20);

            modelBuilder.Entity<ShopSettings>()
                .Property(s => s.TikTokPixelId)
                .HasMaxLength(32);

            modelBuilder.Entity<ShopSettings>()
                .Property(s => s.GoogleAnalyticsId)
                .HasMaxLength(24);

            modelBuilder.Entity<ShopSettings>().Property(s => s.MetaCapiToken).HasMaxLength(512);
            modelBuilder.Entity<ShopSettings>().Property(s => s.TikTokEventsToken).HasMaxLength(512);
            modelBuilder.Entity<ShopSettings>().Property(s => s.GoogleAnalyticsApiSecret).HasMaxLength(512);

            modelBuilder.Entity<DeliveryOption>()
                .Property(o => o.Method)
                .HasConversion<string>()
                .HasMaxLength(20);

            modelBuilder.Entity<DeliveryOption>()
                .HasIndex(o => o.Method)
                .IsUnique();

            modelBuilder.Entity<DeliveryOption>().Property(o => o.LabelNo).HasMaxLength(80);
            modelBuilder.Entity<DeliveryOption>().Property(o => o.LabelEn).HasMaxLength(80);
            modelBuilder.Entity<DeliveryOption>().Property(o => o.DescriptionNo).HasMaxLength(300);
            modelBuilder.Entity<DeliveryOption>().Property(o => o.DescriptionEn).HasMaxLength(300);

            modelBuilder.Entity<Order>(order =>
            {
                order.Property(o => o.Reference).HasMaxLength(64);
                order.HasIndex(o => o.Reference).IsUnique();
                order.Property(o => o.VippsReference).HasMaxLength(64);
                order.HasIndex(o => o.VippsReference).IsUnique();
                order.Property(o => o.PaymentLinkTokenHash).HasMaxLength(64);
                order.HasIndex(o => o.PaymentLinkTokenHash).IsUnique();
                order.Property(o => o.PublicToken).HasMaxLength(64);
                order.HasIndex(o => o.PublicToken).IsUnique();
                order.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
                order.Property(o => o.Locale).HasMaxLength(5);
                order.Property(o => o.BuyerName).HasMaxLength(120);
                order.Property(o => o.BuyerEmail).HasMaxLength(200);
                order.Property(o => o.BuyerPhone).HasMaxLength(30);
                order.Property(o => o.StreetAddress).HasMaxLength(200);
                order.Property(o => o.PostalCode).HasMaxLength(10);
                order.Property(o => o.City).HasMaxLength(100);
                order.Property(o => o.DeliveryMethod).HasConversion<string>().HasMaxLength(20);
                order.Property(o => o.DeliveryLabel).HasMaxLength(80);
                order.Property(o => o.PickupNote).HasMaxLength(500);
                order.Property(o => o.BuildTitle).HasMaxLength(200);
                order.Property(o => o.BuildSlug).HasMaxLength(160);
                order.Property(o => o.InvoiceNumber).HasMaxLength(50);
                order.Property(o => o.PendingRefundKey).HasMaxLength(100);
                order.Property(o => o.TermsVersion).HasMaxLength(40);
                order.Property(o => o.TermsAcceptedIp).HasMaxLength(45);
                order.Property(o => o.TermsTitle).HasMaxLength(200);
                order.Property(o => o.TermsLocale).HasMaxLength(5);
                order.Property(o => o.ShippingNote).HasMaxLength(500);
                order.Property(o => o.MarketingConsentId).HasMaxLength(64);
                order.Property(o => o.MarketingNoticeVersion).HasMaxLength(64);
                order.Property(o => o.Fbp).HasMaxLength(256);
                order.Property(o => o.Fbc).HasMaxLength(256);
                order.Property(o => o.Ttp).HasMaxLength(256);
                order.Property(o => o.Ttclid).HasMaxLength(1000);
                order.Property(o => o.GaClientId).HasMaxLength(64);
                order.Property(o => o.ClientIp).HasMaxLength(45);
                order.Property(o => o.ClientUserAgent).HasMaxLength(512);
                order.Property(o => o.EventSourceUrl).HasMaxLength(2048);
                order.HasIndex(o => o.CreatedAt);
                order.Property(o => o.Version).IsRowVersion();

                // Deleting a build keeps its orders, which carry their own copy of the build details.
                order.HasOne(o => o.PcBuild)
                    .WithMany()
                    .HasForeignKey(o => o.PcBuildId)
                    .OnDelete(DeleteBehavior.SetNull);

                order.HasMany(o => o.Payments)
                    .WithOne()
                    .HasForeignKey(p => p.OrderId)
                    .OnDelete(DeleteBehavior.Cascade);

                order.HasMany(o => o.Refunds)
                    .WithOne()
                    .HasForeignKey(r => r.OrderId)
                    .OnDelete(DeleteBehavior.Cascade);

                order.HasMany(o => o.Notices)
                    .WithOne()
                    .HasForeignKey(n => n.OrderId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<OrderNotice>(notice =>
            {
                notice.Property(n => n.Kind).HasConversion<string>().HasMaxLength(30);
                notice.Property(n => n.VippsEvent).HasMaxLength(20);
                notice.Property(n => n.GaveUpOn).HasMaxLength(60);
                notice.HasIndex(n => n.OrderId);
                // The owner hears once about each email that used all its tries.
                notice.HasIndex(n => new { n.OrderId, n.GaveUpOn }).IsUnique();
            });

            modelBuilder.Entity<OrderPayment>(payment =>
            {
                payment.Property(p => p.VippsReference).HasMaxLength(64);
                payment.HasIndex(p => p.VippsReference).IsUnique();
                payment.Property(p => p.State).HasMaxLength(20);
                payment.HasIndex(p => p.OrderId);
            });

            modelBuilder.Entity<OrderRefund>(refund =>
            {
                refund.Property(r => r.IdempotencyKey).HasMaxLength(100);
                refund.Property(r => r.Source).HasConversion<string>().HasMaxLength(20);
                refund.HasIndex(r => r.OrderId);
            });

            modelBuilder.Entity<Enquiry>(enquiry =>
            {
                enquiry.Property(e => e.Name).HasMaxLength(120);
                enquiry.Property(e => e.Email).HasMaxLength(200);
                enquiry.Property(e => e.Phone).HasMaxLength(30);
                enquiry.Property(e => e.UseCase).HasMaxLength(160);
                enquiry.Property(e => e.BudgetNok).HasMaxLength(20);
                enquiry.Property(e => e.ReferralSource).HasMaxLength(20);
                enquiry.Property(e => e.BuildSlug).HasMaxLength(160);
                enquiry.Property(e => e.BuildTitle).HasMaxLength(200);
                enquiry.Property(e => e.Locale).HasMaxLength(10);
                enquiry.Property(e => e.Message).HasMaxLength(4000);
                enquiry.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
                enquiry.HasIndex(e => e.CreatedAt);

                enquiry.HasOne(e => e.AssignedUser)
                    .WithMany()
                    .HasForeignKey(e => e.AssignedUserId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            modelBuilder.Entity<OutsideSalesMonth>()
                .HasKey(m => m.Month);

            modelBuilder.Entity<PcBuild>()
                .Property(b => b.Version)
                .IsRowVersion();

            modelBuilder.Entity<PcBuild>()
                .HasOne<Order>()
                .WithMany()
                .HasForeignKey(b => b.HeldByOrderId)
                .OnDelete(DeleteBehavior.SetNull);

            // The page sections keep the table the home page started in, with one row per page key and locale.
            modelBuilder.AddAppKitPageSections(o => o.TableName = "HomePageContents");

            modelBuilder.Entity<PageSectionImage>()
                .HasKey(i => new { i.PageKey, i.Locale, i.ContentImageId });

            // Cascade, like an article image: deleting the image itself is the admin's choice.
            modelBuilder.Entity<PageSectionImage>()
                .HasOne(i => i.ContentImage)
                .WithMany()
                .HasForeignKey(i => i.ContentImageId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PcBuild>()
                .HasIndex(b => b.Slug)
                .IsUnique();

            modelBuilder.Entity<PcBuild>()
                .Property(b => b.Availability)
                .HasConversion<string>()
                .HasMaxLength(20);

            modelBuilder.Entity<PcBuildTranslation>()
                .HasIndex(t => new { t.PcBuildId, t.Locale })
                .IsUnique();

            modelBuilder.Entity<PcBuildTranslation>()
                .HasOne(t => t.PcBuild)
                .WithMany(b => b.Translations)
                .HasForeignKey(t => t.PcBuildId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PcBuildComponent>()
                .HasOne(c => c.PcBuild)
                .WithMany(b => b.Components)
                .HasForeignKey(c => c.PcBuildId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PcBuildImage>()
                .HasIndex(i => new { i.PcBuildId, i.ContentImageId })
                .IsUnique();

            modelBuilder.Entity<PcBuildImage>()
                .HasOne(i => i.PcBuild)
                .WithMany(b => b.Images)
                .HasForeignKey(i => i.PcBuildId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PcBuildImage>()
                .HasOne(i => i.ContentImage)
                .WithMany()
                .HasForeignKey(i => i.ContentImageId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Article>()
                .HasIndex(a => a.Slug)
                .IsUnique();

            modelBuilder.Entity<Article>()
                .HasOne(a => a.CoverImage)
                .WithMany()
                .HasForeignKey(a => a.CoverImageId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<ArticleTranslation>()
                .HasIndex(t => new { t.ArticleId, t.Locale })
                .IsUnique();

            modelBuilder.Entity<ArticleTranslation>()
                .HasOne(t => t.Article)
                .WithMany(a => a.Translations)
                .HasForeignKey(t => t.ArticleId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ArticleImage>()
                .HasKey(i => new { i.ArticleId, i.ContentImageId });

            modelBuilder.Entity<ArticleImage>()
                .HasOne(i => i.Article)
                .WithMany(a => a.Images)
                .HasForeignKey(i => i.ArticleId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ArticleImage>()
                .HasOne(i => i.ContentImage)
                .WithMany()
                .HasForeignKey(i => i.ContentImageId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ContentVersion>()
                .HasIndex(v => new { v.EntityType, v.EntityId, v.Number })
                .IsUnique();

            modelBuilder.Entity<ContentVersion>()
                .Property(v => v.Snapshot)
                .HasColumnType("jsonb");

            modelBuilder.Entity<ContentVersion>()
                .HasIndex(v => v.CreatedAt);

            modelBuilder.Entity<ContentVersionImage>()
                .HasKey(i => new { i.ContentVersionId, i.ContentImageId });

            modelBuilder.Entity<ContentVersionImage>()
                .HasOne(i => i.ContentVersion)
                .WithMany(v => v.Images)
                .HasForeignKey(i => i.ContentVersionId)
                .OnDelete(DeleteBehavior.Cascade);

            // Restrict: an image a kept version holds cannot be deleted directly. It goes when pruning drops the last
            // version that holds it, through the orphan cleanup.
            modelBuilder.Entity<ContentVersionImage>()
                .HasOne(i => i.ContentImage)
                .WithMany()
                .HasForeignKey(i => i.ContentImageId)
                .OnDelete(DeleteBehavior.Restrict);

            // No foreign key to the item: its table depends on EntityType. The item's delete removes its suggestions.
            modelBuilder.Entity<ContentSuggestion>()
                .HasIndex(s => new { s.EntityType, s.EntityId, s.Status });

            modelBuilder.Entity<ContentSuggestion>()
                .Property(s => s.Snapshot)
                .HasColumnType("jsonb");

            modelBuilder.Entity<ContentSuggestion>()
                .Property(s => s.BaseSnapshot)
                .HasColumnType("jsonb");

            modelBuilder.Entity<ContentSuggestion>()
                .HasIndex(s => new { s.Status, s.CreatedAt });

            modelBuilder.Entity<ContentSuggestion>()
                .HasIndex(s => new { s.Status, s.DecidedAt });

            modelBuilder.Entity<ContentSuggestionImage>()
                .HasKey(i => new { i.ContentSuggestionId, i.ContentImageId });

            modelBuilder.Entity<ContentSuggestionImage>()
                .HasOne(i => i.ContentSuggestion)
                .WithMany(s => s.Images)
                .HasForeignKey(i => i.ContentSuggestionId)
                .OnDelete(DeleteBehavior.Cascade);

            // Restrict, like a version image: an image a kept suggestion holds cannot be deleted directly. It can go
            // through the orphan cleanup only after the last suggestion that holds it is removed.
            modelBuilder.Entity<ContentSuggestionImage>()
                .HasOne(i => i.ContentImage)
                .WithMany()
                .HasForeignKey(i => i.ContentImageId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<ArticleSlugRedirect>()
                .HasOne(r => r.Article)
                .WithMany(a => a.Redirects)
                .HasForeignKey(r => r.ArticleId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<FaqItem>()
                .HasIndex(f => f.Anchor)
                .IsUnique();

            modelBuilder.Entity<FaqItemTranslation>()
                .HasIndex(t => new { t.FaqItemId, t.Locale })
                .IsUnique();

            modelBuilder.Entity<FaqItemTranslation>()
                .HasOne(t => t.FaqItem)
                .WithMany(f => f.Translations)
                .HasForeignKey(t => t.FaqItemId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PcBuildComponent>()
                .HasOne(c => c.ComponentPart)
                .WithMany()
                .HasForeignKey(c => c.ComponentPartId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<PcBuildComponent>()
                .HasOne(c => c.ComponentCategory)
                .WithMany()
                .HasForeignKey(c => c.ComponentCategoryId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<BuildClass>()
                .HasIndex(c => c.Key)
                .IsUnique();

            modelBuilder.Entity<BuildClassTranslation>()
                .HasIndex(t => new { t.BuildClassId, t.Locale })
                .IsUnique();

            modelBuilder.Entity<BuildClassTranslation>()
                .HasOne(t => t.BuildClass)
                .WithMany(c => c.Translations)
                .HasForeignKey(t => t.BuildClassId)
                .OnDelete(DeleteBehavior.Cascade);

            // Deleting a class leaves its builds in place, without one.
            modelBuilder.Entity<PcBuild>()
                .HasOne(b => b.BuildClass)
                .WithMany()
                .HasForeignKey(b => b.BuildClassId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<ComponentCondition>()
                .HasIndex(c => c.Key)
                .IsUnique();

            modelBuilder.Entity<ComponentConditionTranslation>()
                .HasIndex(t => new { t.ComponentConditionId, t.Locale })
                .IsUnique();

            modelBuilder.Entity<ComponentConditionTranslation>()
                .HasOne(t => t.ComponentCondition)
                .WithMany(c => c.Translations)
                .HasForeignKey(t => t.ComponentConditionId)
                .OnDelete(DeleteBehavior.Cascade);

            // Deleting a condition leaves the parts in place, without one.
            modelBuilder.Entity<PcBuildComponent>()
                .HasOne(c => c.Condition)
                .WithMany()
                .HasForeignKey(c => c.ComponentConditionId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<ComponentCategory>()
                .HasIndex(c => c.Key)
                .IsUnique();

            modelBuilder.Entity<ComponentCategoryTranslation>()
                .HasIndex(t => new { t.ComponentCategoryId, t.Locale })
                .IsUnique();

            modelBuilder.Entity<ComponentCategoryTranslation>()
                .HasOne(t => t.ComponentCategory)
                .WithMany(c => c.Translations)
                .HasForeignKey(t => t.ComponentCategoryId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ComponentPartTranslation>()
                .HasIndex(t => new { t.ComponentPartId, t.Locale })
                .IsUnique();

            modelBuilder.Entity<ComponentPartTranslation>()
                .HasOne(t => t.ComponentPart)
                .WithMany(p => p.Translations)
                .HasForeignKey(t => t.ComponentPartId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PcBuildComponentTranslation>()
                .HasIndex(t => new { t.PcBuildComponentId, t.Locale })
                .IsUnique();

            modelBuilder.Entity<PcBuildComponentTranslation>()
                .HasOne(t => t.PcBuildComponent)
                .WithMany(c => c.Translations)
                .HasForeignKey(t => t.PcBuildComponentId)
                .OnDelete(DeleteBehavior.Cascade);

            // A manufacturer name is unique in any case. EF Core cannot model an index on lower("Name"), so the
            // ManufacturerNameIgnoresCase migration creates it in SQL.

            // A part name is unique per category and manufacturer in any case, also among parts with no manufacturer.
            // EF Core cannot model that index, so the PartNameIgnoresCase migration creates it in SQL.
            // IX_ComponentParts_CategoryId comes from EF Core's foreign key convention, as the model has no other index on it.

            modelBuilder.Entity<ComponentPart>()
                .HasOne(p => p.Category)
                .WithMany()
                .HasForeignKey(p => p.CategoryId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ComponentPart>()
                .HasOne(p => p.Manufacturer)
                .WithMany()
                .HasForeignKey(p => p.ManufacturerId)
                .OnDelete(DeleteBehavior.SetNull);
        }
    }
}
