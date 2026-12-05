using System.Text.RegularExpressions;

namespace Caligo.Api.Chat;

public static partial class ChatAvatars
{
    public const int SetSize = 48;

    public static string Clean(string? avatar)
    {
        if (string.IsNullOrWhiteSpace(avatar))
        {
            return string.Empty;
        }

        var set = SetPattern().Match(avatar);

        if (set.Success)
        {
            var number = int.Parse(set.Groups[1].Value);

            return number is >= 1 and <= SetSize ? $"set/{number:00}" : string.Empty;
        }

        return OwnPattern().IsMatch(avatar) ? avatar.ToLowerInvariant() : string.Empty;
    }

    [GeneratedRegex("^set/([0-9]{1,2})$")]
    private static partial Regex SetPattern();

    [GeneratedRegex("^own/[0-9a-fA-F]{8,16}$")]
    private static partial Regex OwnPattern();
}
