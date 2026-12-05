namespace Caligo.Catalog.Infrastructure.Chat
{
    public class ChatProfileRow
    {
        public int UserId { get; set; }

        public string Avatar { get; set; } = string.Empty;

        public DateTime UpdatedAt { get; set; }
    }
}
