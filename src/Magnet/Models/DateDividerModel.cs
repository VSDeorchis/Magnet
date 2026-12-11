namespace Magnet.Models;

public sealed class DateDividerModel(DateTime date) : ConversationEntryModel
{
    public DateTime Date { get; } = date.Date;

    public string DateText => Date.ToString("dddd, MMMM d, yyyy");
}
