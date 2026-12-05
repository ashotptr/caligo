using System.ComponentModel.DataAnnotations;

namespace Caligo.Api.Dtos;

public class InteractionRequest
{
    public bool? Liked { get; set; }

    public float? Rating { get; set; }
}

public class CommentRequest
{
    [Required]
    public string Comment { get; set; } = string.Empty;

    public float? At { get; set; }
}

public class SongNoteRequest
{
    public string? Note { get; set; }
}

public class DescriptionRequest
{
    public string? Description { get; set; }
}

public class WatchRequest
{
    public float? Timestamp { get; set; }
}

public class CastPaymentRequest
{
    public float? Payment { get; set; }
}

public class StreamingProfileRequest
{
    [Required]
    public string FirstName { get; set; } = string.Empty;

    [Required]
    public string LastName { get; set; } = string.Empty;

    public DateOnly DateOfBirth { get; set; }

    [Required]
    public string Gender { get; set; } = string.Empty;

    public int? SubscriptionPlanId { get; set; }
}
