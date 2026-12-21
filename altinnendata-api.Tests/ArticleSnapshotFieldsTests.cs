using System.Text.Json;
using altinnendata_api.Features.Articles;
using altinnendata_api.Features.Suggestions;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The field by field compare and apply that article suggestions use.</summary>
public class ArticleSnapshotFieldsTests
{
    private static JsonElement Sections(string text) =>
        JsonDocument.Parse("[{\"type\":\"text\",\"text\":\"" + text + "\"}]").RootElement.Clone();

    private static ArticleSnapshot Article() => new(
        "min-artikkel", true, "cover1",
        [
            new ArticleSnapshotTranslation("no", "Tittel", "Ingress", Sections("Norsk")),
            new ArticleSnapshotTranslation("en", "Title", "Summary", Sections("English"))
        ]);

    private static ArticleSnapshot WithNo(ArticleSnapshot a, Func<ArticleSnapshotTranslation, ArticleSnapshotTranslation> f) =>
        a with { Translations = [f(a.Translations[0]), a.Translations[1]] };

    [Fact]
    public void Changed_is_empty_for_the_same_article()
    {
        Assert.Empty(ArticleSnapshotFields.Changed(Article(), Article()));
    }

    [Fact]
    public void Changed_names_each_field_alone()
    {
        var a = Article();
        Assert.Equal(["title:no"], ArticleSnapshotFields.Changed(a, WithNo(a, t => t with { Title = "Ny" })));
        Assert.Equal(["summary:no"], ArticleSnapshotFields.Changed(a, WithNo(a, t => t with { Summary = "Ny" })));
        Assert.Equal(["body:no"], ArticleSnapshotFields.Changed(a, WithNo(a, t => t with { Sections = Sections("Ny") })));
        Assert.Equal(["cover"], ArticleSnapshotFields.Changed(a, a with { CoverImageId = null }));
    }

    [Fact]
    public void Changed_ignores_slug_published_and_translation_order()
    {
        var a = Article();
        var other = a with { Slug = "annen", Published = false, Translations = [a.Translations[1], a.Translations[0]] };

        Assert.Empty(ArticleSnapshotFields.Changed(a, other));
    }

    [Fact]
    public void Changed_counts_a_removed_or_added_locale_as_its_three_fields()
    {
        var a = Article();
        var onlyNo = a with { Translations = [a.Translations[0]] };

        Assert.Equal(["title:en", "summary:en", "body:en"], ArticleSnapshotFields.Changed(a, onlyNo));
        Assert.Equal(["title:en", "summary:en", "body:en"], ArticleSnapshotFields.Changed(onlyNo, a));
    }

    [Fact]
    public void Changed_normalizes_a_supported_locale()
    {
        var a = Article();
        var shouting = a with { Translations = [a.Translations[0] with { Locale = "NO" }, a.Translations[1]] };

        Assert.Empty(ArticleSnapshotFields.Changed(a, shouting));
    }

    [Fact]
    public void Apply_takes_only_the_given_fields_from_the_proposal()
    {
        var current = WithNo(Article(), t => t with { Summary = "Eierens ingress" });
        var proposed = WithNo(Article(), t => t with { Title = "Ny tittel", Summary = "Forslag" }) with { CoverImageId = "cover2" };

        var applied = ArticleSnapshotFields.Apply(current, proposed, ["title:no"]);

        Assert.Equal("Ny tittel", applied.Translations[0].Title);
        Assert.Equal("Eierens ingress", applied.Translations[0].Summary);
        Assert.Equal("cover1", applied.CoverImageId);
        Assert.Equal("Title", applied.Translations[1].Title);
    }

    [Fact]
    public void Apply_takes_the_body_of_one_locale_as_a_whole()
    {
        var current = Article();
        var proposed = WithNo(Article(), t => t with { Sections = Sections("Ny") });

        var applied = ArticleSnapshotFields.Apply(current, proposed, ["body:no"]);

        Assert.True(ArticleSnapshotFields.Same(applied, proposed));
        Assert.Equal("Ny", applied.Translations[0].Sections[0].GetProperty("text").GetString());
    }

    [Fact]
    public void Apply_never_touches_slug_or_published()
    {
        var current = Article();
        var proposed = Article() with { Slug = "annen", Published = false, CoverImageId = "cover2" };

        var applied = ArticleSnapshotFields.Apply(current, proposed, ["cover"]);

        Assert.Equal("min-artikkel", applied.Slug);
        Assert.True(applied.Published);
        Assert.Equal("cover2", applied.CoverImageId);
    }

    [Fact]
    public void Apply_adds_and_removes_single_locales_and_keeps_the_stored_order()
    {
        var current = Article();
        var onlyNo = current with { Translations = [current.Translations[0]] };

        var removed = ArticleSnapshotFields.Apply(current, onlyNo, ["title:en", "summary:en", "body:en"]);
        Assert.Equal("no", Assert.Single(removed.Translations).Locale);

        var added = ArticleSnapshotFields.Apply(onlyNo, current, ["title:en", "summary:en", "body:en"]);
        Assert.Equal(["no", "en"], added.Translations.Select(t => t.Locale));
        Assert.True(ArticleSnapshotFields.Same(current, added));
    }

    [Fact]
    public void Apply_with_no_fields_is_the_current_article()
    {
        var current = Article();

        Assert.True(ArticleSnapshotFields.Same(current, ArticleSnapshotFields.Apply(current, Article() with { CoverImageId = null }, [])));
    }

    [Fact]
    public void Apply_refuses_an_unknown_field()
    {
        Assert.Throws<ArgumentException>(() => ArticleSnapshotFields.Apply(Article(), Article(), ["slug"]));
    }

    [Fact]
    public void Outdated_is_true_when_a_changed_field_changed_on_the_article()
    {
        var a = Article();

        Assert.True(ArticleSnapshotFields.Outdated(a, WithNo(a, t => t with { Title = "Forslag" }), WithNo(a, t => t with { Title = "Eier" })));
    }

    [Fact]
    public void Outdated_is_false_when_only_other_fields_changed()
    {
        var a = Article();
        var proposed = WithNo(a, t => t with { Title = "Forslag" });
        var current = WithNo(a, t => t with { Sections = Sections("Eier") }) with { CoverImageId = null };

        Assert.False(ArticleSnapshotFields.Outdated(a, proposed, current));
    }

    [Fact]
    public void Outdated_is_true_when_the_change_is_already_in_place()
    {
        var a = Article();
        var proposed = WithNo(a, t => t with { Title = "Forslag" });

        Assert.True(ArticleSnapshotFields.Outdated(a, proposed, proposed));
        Assert.True(ArticleSnapshotFields.Outdated(a, a, a));
    }

    [Fact]
    public void Body_compares_by_json_value_not_by_text()
    {
        var a = Article();
        var reordered = WithNo(a, t => t with
        {
            Sections = JsonDocument.Parse("[{\"text\":\"Norsk\",\"type\":\"text\",\"n\":1.0}]").RootElement.Clone()
        });
        var baseline = WithNo(a, t => t with
        {
            Sections = JsonDocument.Parse("[{\"type\":\"text\",\"text\":\"Norsk\",\"n\":1}]").RootElement.Clone()
        });

        Assert.Empty(ArticleSnapshotFields.Changed(baseline, reordered));

        var proposed = WithNo(baseline, t => t with { Title = "Forslag" });
        Assert.False(ArticleSnapshotFields.Outdated(baseline, proposed, reordered));
    }
}
