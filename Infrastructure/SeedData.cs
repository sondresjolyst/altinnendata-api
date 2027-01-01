using Microsoft.EntityFrameworkCore;
using altinnendata_api.Models;
using altinnendata_api.Models.Admin;

namespace altinnendata_api.Infrastructure
{
    /// <summary>
    /// Seeds the site settings row and the component categories a PC build is described with. Existing rows are left
    /// alone. Each seed runs under <see cref="SeedLock"/>.
    /// </summary>
    public static class SeedData
    {
        private static readonly (string Key, int SortOrder, string No, string En)[] Categories =
        [
            ("cpu", 10, "Prosessor", "Processor"),
            ("cooling", 20, "Kjøling", "Cooling"),
            ("motherboard", 30, "Hovedkort", "Motherboard"),
            ("memory", 40, "Minne", "Memory"),
            ("gpu", 50, "Skjermkort", "Graphics card"),
            ("storage", 60, "Lagring", "Storage"),
            ("psu", 70, "Strømforsyning", "Power supply"),
            ("case", 80, "Kabinett", "Case"),
            ("fans", 90, "Vifter", "Fans"),
            ("os", 100, "Operativsystem", "Operating system")
        ];

        public static Task EnsureAppSettingsAsync(ApplicationDbContext db, CancellationToken ct = default) =>
            SeedLock.RunAsync(db, async token =>
            {
                if (await db.AppSettings.AnyAsync(a => a.Id == 1, token)) return;
                db.AppSettings.Add(new AppSettings());
                await db.SaveChangesAsync(token);
            }, ct);

        public static Task EnsureComponentCategoriesAsync(ApplicationDbContext db, CancellationToken ct = default) =>
            SeedLock.RunAsync(db, token => AddMissingCategoriesAsync(db, token), ct);

        private static async Task AddMissingCategoriesAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var existing = await db.ComponentCategories.Select(c => c.Key).ToListAsync(ct);
            var missing = Categories.Where(c => !existing.Contains(c.Key)).ToList();
            if (missing.Count == 0) return;

            foreach (var (key, sortOrder, no, en) in missing)
            {
                db.ComponentCategories.Add(new ComponentCategory
                {
                    Key = key,
                    SortOrder = sortOrder,
                    Translations =
                    [
                        new ComponentCategoryTranslation { Locale = "no", Name = no },
                        new ComponentCategoryTranslation { Locale = "en", Name = en }
                    ]
                });
            }

            await db.SaveChangesAsync(ct);
        }

    }
}
