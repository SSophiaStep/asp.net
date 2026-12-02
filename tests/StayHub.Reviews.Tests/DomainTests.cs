using StayHub.Reviews.Domain.Entities;
using StayHub.Reviews.Domain.Exceptions;
using StayHub.Reviews.Domain.ValueObjects;

namespace StayHub.Reviews.Tests;

/// <summary>Доменний шар: правила перевіряються без жодного звернення до БД.</summary>
public class DomainTests
{
    private static Author Olena => new(1, "Олена Коваль", "UA");

    [Fact]
    public void Rating_10_throws_DomainException_without_database()
        => Assert.Throws<DomainException>(() => new Review(1, "Готель", Olena, new Rating(10), "text"));

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void Rating_value_object_validates_range(int value)
        => Assert.Throws<DomainException>(() => new Rating(value));

    [Fact]
    public void Value_objects_are_compared_by_value()
    {
        Assert.Equal(new Author(1, "Олена Коваль", "ua"), new Author(1, "Олена Коваль", "UA"));
        Assert.NotEqual(new Author(1, "Олена", null), new Author(2, "Олена", null));
        Assert.True(new Rating(5) == new Rating(5));
        Assert.Equal(new StayPeriod(new DateTime(2026, 11, 1), new DateTime(2026, 11, 5)).Nights, 4);
    }

    [Fact]
    public void Author_requires_display_name_and_valid_country()
    {
        Assert.Throws<DomainException>(() => new Author(1, " "));
        Assert.Throws<DomainException>(() => new Author(1, "Olena", "UKR"));
    }

    [Fact]
    public void Verified_review_requires_stay_period()
        => Assert.Throws<DomainException>(() =>
            new Review(1, "Готель", Olena, new Rating(5), "text", bookingId: 5, stay: null));

    [Fact]
    public void Comments_are_embedded_and_hidden_review_rejects_comments()
    {
        var review = new Review(1, "Готель", Olena, new Rating(4), "Добре");
        review.AddComment("Готель", CommentKind.HotelReply, "Дякуємо");
        Assert.Single(review.Comments);
        Assert.NotNull(review.UpdatedAt);

        review.Hide();
        Assert.Throws<DomainException>(() => review.AddComment("Гість", CommentKind.Guest, "?"));
        Assert.Throws<DomainException>(() => review.Hide());
    }

    [Fact]
    public void Sub_ratings_are_validated()
    {
        var review = new Review(1, "Готель", Olena, new Rating(4), "Добре");
        Assert.Throws<DomainException>(() => review.SetSubRatings(new Dictionary<string, int> { ["wifi"] = 9 }));
        review.SetSubRatings(new Dictionary<string, int> { ["wifi"] = 3 });
        Assert.Equal(3, review.SubRatings["wifi"]);
    }

    [Fact]
    public void Discussion_keeps_preview_of_last_3_messages()
    {
        var discussion = new Discussion(1, "Готель", "Паркінг", Olena, ["Parking", "parking"]);
        for (var i = 1; i <= 5; i++)
            discussion.RegisterMessage(new Message(discussion.Id, Olena, $"Повідомлення {i} " + new string('x', 300)));

        Assert.Equal(5, discussion.MessagesCount);
        Assert.Equal(3, discussion.LastMessages.Count);
        Assert.StartsWith("Повідомлення 3", discussion.LastMessages.First().Text);
        Assert.True(discussion.LastMessages.All(m => m.Text.Length <= MessagePreview.MaxTextLength));
        Assert.Single(discussion.Tags);                                   // теги нормалізуються

        discussion.Close();
        Assert.Throws<DomainException>(() => discussion.RegisterMessage(new Message(discussion.Id, Olena, "late")));
    }

    [Fact]
    public void Version_is_bumped_and_can_be_rolled_back()
    {
        var review = new Review(1, "Готель", Olena, new Rating(4), "Добре");
        review.BumpVersion();
        Assert.Equal(1, review.Version);
        review.RollbackVersion(0);
        Assert.Equal(0, review.Version);
    }
}
