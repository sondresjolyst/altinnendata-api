using altinnendata_api.Features.Faq;
using altinnendata_api.Features.Suggestions;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The field by field compare and apply that FAQ suggestions use.</summary>
public class FaqSnapshotFieldsTests
{
    private static FaqSnapshot Faq() => new(
        "garanti", true,
        [
            new FaqSnapshotTranslation("no", "Hva er garantien?", "To ar."),
            new FaqSnapshotTranslation("en", "What is the warranty?", "Two years.")
        ]);

    [Fact]
    public void Changed_is_empty_for_the_same_item()
    {
        Assert.Empty(FaqSnapshotFields.Changed(Faq(), Faq()));
    }

    [Fact]
    public void Changed_covers_question_and_answer_together()
    {
        var f = Faq();
        var question = f with { Translations = [f.Translations[0] with { Question = "Ny?" }, f.Translations[1]] };
        var answer = f with { Translations = [f.Translations[0], f.Translations[1] with { Answer = "Tre years." }] };

        Assert.Equal(["translation:no"], FaqSnapshotFields.Changed(f, question));
        Assert.Equal(["translation:en"], FaqSnapshotFields.Changed(f, answer));
    }

    [Fact]
    public void Changed_ignores_anchor_published_and_order()
    {
        var f = Faq();

        Assert.Empty(FaqSnapshotFields.Changed(f, f with { Anchor = "annet", IsPublished = false, Translations = [f.Translations[1], f.Translations[0]] }));
    }

    [Fact]
    public void Changed_counts_a_removed_or_added_locale_as_that_locale()
    {
        var f = Faq();
        var onlyNo = f with { Translations = [f.Translations[0]] };

        Assert.Equal(["translation:en"], FaqSnapshotFields.Changed(f, onlyNo));
        Assert.Equal(["translation:en"], FaqSnapshotFields.Changed(onlyNo, f));
    }

    [Fact]
    public void Changed_normalizes_a_supported_locale()
    {
        var f = Faq();

        Assert.Empty(FaqSnapshotFields.Changed(f, f with { Translations = [f.Translations[0] with { Locale = "NO" }, f.Translations[1]] }));
    }

    [Fact]
    public void Apply_takes_only_the_given_locale_and_keeps_anchor_and_published()
    {
        var current = Faq() with { Anchor = "eier", IsPublished = false };
        var proposed = Faq() with
        {
            Anchor = "forslag",
            IsPublished = true,
            Translations = [new("no", "Ny?", "Nytt."), new("en", "New?", "New.")]
        };

        var applied = FaqSnapshotFields.Apply(current, proposed, ["translation:no"]);

        Assert.Equal("eier", applied.Anchor);
        Assert.False(applied.IsPublished);
        Assert.Equal(("Ny?", "Nytt."), (applied.Translations[0].Question, applied.Translations[0].Answer));
        Assert.Equal("What is the warranty?", applied.Translations[1].Question);
    }

    [Fact]
    public void Apply_adds_and_removes_single_locales_and_keeps_the_stored_order()
    {
        var f = Faq();
        var onlyNo = f with { Translations = [f.Translations[0]] };

        Assert.Equal("no", Assert.Single(FaqSnapshotFields.Apply(f, onlyNo, ["translation:en"]).Translations).Locale);
        Assert.Equal(["no", "en"], FaqSnapshotFields.Apply(onlyNo, f, ["translation:en"]).Translations.Select(t => t.Locale));
    }

    [Fact]
    public void Apply_with_no_fields_is_the_current_item()
    {
        var f = Faq();

        Assert.True(FaqSnapshotFields.Same(f, FaqSnapshotFields.Apply(f, f with { Translations = [] }, [])));
    }

    [Fact]
    public void Apply_refuses_an_unknown_field()
    {
        Assert.Throws<ArgumentException>(() => FaqSnapshotFields.Apply(Faq(), Faq(), ["anchor"]));
    }

    [Fact]
    public void Outdated_is_true_when_a_changed_field_changed_on_the_item()
    {
        var f = Faq();
        var proposed = f with { Translations = [f.Translations[0] with { Answer = "Forslag" }, f.Translations[1]] };
        var current = f with { Translations = [f.Translations[0] with { Answer = "Eier" }, f.Translations[1]] };

        Assert.True(FaqSnapshotFields.Outdated(f, proposed, current));
    }

    [Fact]
    public void Outdated_is_false_when_only_another_locale_changed()
    {
        var f = Faq();
        var proposed = f with { Translations = [f.Translations[0] with { Answer = "Forslag" }, f.Translations[1]] };
        var current = f with { Translations = [f.Translations[0], f.Translations[1] with { Answer = "Eier" }] };

        Assert.False(FaqSnapshotFields.Outdated(f, proposed, current));
    }

    [Fact]
    public void Outdated_is_true_when_the_change_is_already_in_place()
    {
        var f = Faq();
        var proposed = f with { Translations = [f.Translations[0] with { Answer = "Forslag" }, f.Translations[1]] };

        Assert.True(FaqSnapshotFields.Outdated(f, proposed, proposed));
        Assert.True(FaqSnapshotFields.Outdated(f, f, f));
    }
}
