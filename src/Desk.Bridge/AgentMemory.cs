using Microsoft.Data.Sqlite;

namespace Desk.Bridge;

public sealed record MemoryItem(long Id, string Category, string Text, string Keywords, bool Manual, string UpdatedAt, string Title = "");
public sealed record ConversationItem(long Id, string Session, string Question, string Answer, string CreatedAt);

public sealed class AgentMemory : IDisposable
{
    private readonly SqliteConnection db;
    private readonly object gate = new();
    private long revision;
    public long Revision { get { lock (gate) return revision; } }
    public AgentMemory(string directory)
    {
        db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "memory.db") }.ToString());
        db.Open();
        Execute("PRAGMA journal_mode=WAL; CREATE TABLE IF NOT EXISTS memories(id INTEGER PRIMARY KEY, category TEXT NOT NULL, text TEXT NOT NULL, keywords TEXT NOT NULL, manual INTEGER NOT NULL, updated TEXT NOT NULL); " +
            "CREATE TABLE IF NOT EXISTS conversations(id INTEGER PRIMARY KEY, session TEXT NOT NULL, question TEXT NOT NULL, answer TEXT NOT NULL, created TEXT NOT NULL); " +
            "CREATE TABLE IF NOT EXISTS memory_meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);");
        using (var columns = db.CreateCommand())
        {
            columns.CommandText = "SELECT COUNT(*) FROM pragma_table_info('memories') WHERE name='title'";
            if (Convert.ToInt32(columns.ExecuteScalar()) == 0) Execute("ALTER TABLE memories ADD COLUMN title TEXT NOT NULL DEFAULT ''");
        }
        Cleanup();
    }
    private int Execute(string sql, params (string, object)[] parameters)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = sql;
        foreach (var (key, value) in parameters) cmd.Parameters.AddWithValue(key, value);
        return cmd.ExecuteNonQuery();
    }
    public void Cleanup() { lock (gate) Execute("DELETE FROM conversations WHERE created < $time", ("$time", DateTimeOffset.UtcNow.AddDays(-30).ToString("O"))); }
    public List<MemoryItem> List()
    {
        lock (gate)
        {
            using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT id,category,text,keywords,manual,updated,title FROM memories ORDER BY manual DESC,updated DESC";
            using var reader = cmd.ExecuteReader(); var rows = new List<MemoryItem>();
            while (reader.Read()) rows.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetBoolean(4), reader.GetString(5), reader.GetString(6)));
            return rows;
        }
    }
    public long Save(long? id, string category, string text, string keywords = "", bool manual = true, long? expectedRevision = null, string? title = null)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 1500 || category is null || keywords is null || category.Length > 40 || keywords.Length > 500) throw new InvalidDataException("记忆正文需为 1–1500 字，分类最多 40 字。");
        if (title is not null && (title.Length > 80 || title.Any(char.IsControl))) throw new InvalidDataException("记忆条目名称最多 80 个字符。");
        lock (gate)
        {
            if (expectedRevision is { } expected && expected != revision) return 0;
            if (id is { } existing)
            {
                var item = List().FirstOrDefault(m => m.Id == existing);
                if (item is null) throw new InvalidDataException("这条记忆已被删除。");
                if (!manual && item.Manual) return existing;
                title ??= item.Title;
                Execute("UPDATE memories SET category=$category,text=$text,keywords=$keywords,manual=$manual,updated=$at,title=$title WHERE id=$id",
                    ("$category", category.Trim()), ("$text", text.Trim()), ("$keywords", keywords.Trim()), ("$manual", manual), ("$at", DateTimeOffset.UtcNow.ToString("O")), ("$id", existing), ("$title", title.Trim()));
                if (manual) revision++;
                return existing;
            }
            var duplicate = List().FirstOrDefault(m => m.Text.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase));
            if (duplicate is not null) return duplicate.Id;
            Execute("INSERT INTO memories(category,text,keywords,manual,updated,title) VALUES($category,$text,$keywords,$manual,$at,$title)",
                ("$category", category.Trim()), ("$text", text.Trim()), ("$keywords", keywords.Trim()), ("$manual", manual), ("$at", DateTimeOffset.UtcNow.ToString("O")), ("$title", (title ?? "").Trim()));
            using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT last_insert_rowid()";
            if (manual) revision++;
            return (long)cmd.ExecuteScalar()!;
        }
    }
    public void Delete(long? id)
    {
        lock (gate)
        {
            if (id is { } value) Execute("DELETE FROM memories WHERE id=$id", ("$id", value));
            else Execute("DELETE FROM memories");
            // Background extraction only processes new completed turns; incrementing cancels older jobs.
            revision++;
        }
    }
    public void InvalidatePending() { lock (gate) revision++; }
    public long AddConversation(string session, string question, string answer)
    {
        if (question.Length == 0) return 0;
        lock (gate)
        {
            Cleanup();
            Execute("INSERT INTO conversations(session,question,answer,created) VALUES($session,$question,$answer,$at)",
                ("$session", session), ("$question", question[..Math.Min(6000, question.Length)]), ("$answer", answer[..Math.Min(6000, answer.Length)]), ("$at", DateTimeOffset.UtcNow.ToString("O")));
            using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT last_insert_rowid()"; return (long)cmd.ExecuteScalar()!;
        }
    }
    public List<ConversationItem> History()
    {
        lock (gate)
        {
            Cleanup(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT id,session,question,answer,created FROM conversations ORDER BY id DESC LIMIT 200";
            using var reader = cmd.ExecuteReader(); var rows = new List<ConversationItem>();
            while (reader.Read()) rows.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4)));
            return rows;
        }
    }
    public void ClearHistory() { lock (gate) { Execute("DELETE FROM conversations"); revision++; } }
    public string Recall(string question)
    {
        var terms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i + 1 < question.Length; i++) if (!char.IsWhiteSpace(question[i])) terms.Add(question.Substring(i, 2));
        int Score(MemoryItem item) => terms.Count(term => (item.Title + item.Text + item.Keywords + item.Category).Contains(term, StringComparison.OrdinalIgnoreCase));
        var rows = List();
        var selected = rows.Where(m => m.Category is "称呼" or "个人偏好" or "音乐偏好").Take(8)
            .Concat(rows.Where(m => Score(m) > 0).OrderByDescending(Score).Take(8)).DistinctBy(m => m.Id).Take(12);
        var result = string.Join("\n", selected.Select(m => $"[{m.Id}] {m.Category}{(m.Title.Length > 0 ? " / " + m.Title : "")}：{m.Text}"));
        return result[..Math.Min(4000, result.Length)];
    }
    public void Dispose() { lock (gate) db.Dispose(); }
}
