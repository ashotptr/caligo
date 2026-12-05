namespace Caligo.Catalog.Domain.Activity;

public class UserContentInteraction
{
    public const float MinRating = 0f;
    public const float MaxRating = 10f;

    public int ContentId { get; set; }

    public int UserId { get; set; }

    public bool? Liked { get; set; }

    public float? Rating { get; set; }

    public static bool IsValidRating(float? rating) =>
        rating is null || (rating >= MinRating && rating <= MaxRating && !float.IsNaN(rating.Value));
}

public class WatchHistory
{
    public int WatchedContentId { get; set; }

    public int ContentId { get; set; }

    public int UserId { get; set; }

    public float? Timestamp { get; set; }

    public DateTime Date { get; set; }
}

public class Comment
{
    public const int MaxLength = 4000;

    public int CommentId { get; set; }

    public int UserId { get; set; }

    public int ContentId { get; set; }

    public string Text { get; set; } = string.Empty;

    public static string? Validate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "A comment cannot be empty.";
        }

        return text.Trim().Length > MaxLength
            ? $"A comment can be at most {MaxLength} characters."
            : null;
    }
}

public class CommentMoment
{
    public int CommentId { get; set; }

    public float AtSeconds { get; set; }

    public static string? Validate(float? at, float? minutes)
    {
        if (at is not { } seconds)
        {
            return null;
        }

        if (float.IsNaN(seconds) || float.IsInfinity(seconds) || seconds < 0)
        {
            return "A moment must be a time in the song.";
        }

        return minutes is > 0 && seconds > minutes.Value * 60 + 1
            ? "That moment is past the end of the song."
            : null;
    }
}

public class SongNote
{
    public const int MaxLength = 2000;

    public int UserId { get; set; }

    public int ContentId { get; set; }

    public string Note { get; set; } = string.Empty;

    public DateTime UpdatedAt { get; set; }

    public static string? Validate(string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
        {
            return "A note cannot be empty.";
        }

        return note.Trim().Length > MaxLength
            ? $"A note can be at most {MaxLength} characters."
            : null;
    }
}

public class NotificationReason
{
    public int ReasonId { get; set; }

    public string ReasonDescription { get; set; } = string.Empty;
}

public class Notification
{
    public int NotificationId { get; set; }

    public int UserId { get; set; }

    public int ReasonId { get; set; }

    public DateTime NotificationDate { get; set; }
}

public class CurrentContentRecommendation
{
    public int RecommendationId { get; set; }

    public int UserId { get; set; }

    public int ContentId { get; set; }

    public string? RecommendationReason { get; set; }

    public DateTime? RecommendationDate { get; set; }
}
