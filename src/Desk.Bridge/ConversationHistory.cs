using System.Text.Json.Serialization;

namespace Desk.Bridge;

public sealed record ChatMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content);

// Short-lived context for one wake session, independent of long-term memories.
public sealed class ConversationHistory
{
    private readonly List<ChatMessage> messages = new();
    public ChatMessage[] Read() => messages.ToArray();
    public void Clear() => messages.Clear();
    public void Add(string question, string answer)
    {
        if (string.IsNullOrWhiteSpace(question) || string.IsNullOrWhiteSpace(answer)) return;
        messages.Add(new("user", question[..Math.Min(question.Length, 1200)]));
        messages.Add(new("assistant", answer[..Math.Min(answer.Length, 2000)]));
        if (messages.Count > 12) messages.RemoveRange(0, messages.Count - 12);
    }
}
