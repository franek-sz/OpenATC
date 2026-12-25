using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenATC.Server;

/// <summary>
/// Saves what the pilot chooses in the Radio Web UI to config/openatc.json. Only the values concerned are rewritten,
/// so the comments and everything else in the file stay as they are.
/// </summary>
public sealed class SettingsFile(string path)
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly Lock _lock = new();

    /// <summary>The file OpenATC was configured with, or a new one next to the example.</summary>
    public static SettingsFile Default()
    {
        var file = Path.Combine("config", "openatc.json");
        return new(Repository.Find(file)
            ?? (Repository.Find(Path.Combine("config", "openatc.example.json")) is { } example
                ? Path.Combine(Path.GetDirectoryName(example)!, "openatc.json") : Path.GetFullPath(file)));
    }

    /// <param name="settings">Names as in configuration, e.g. "OpenAtc:Stt:InputDevice".</param>
    /// <exception cref="IOException">The file cannot be written, or is not valid.</exception>
    public void Save(params (string Name, JsonNode? Value)[] settings)
    {
        lock (_lock)
        {
            try
            {
                var text = File.Exists(path) ? File.ReadAllText(path) : "{\n}\n";
                foreach (var (name, value) in settings) text = Set(text, name.Split(':'), value);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                // Written aside first: a crash halfway must not cost the pilot the whole file.
                var unfinished = path + ".partial";
                File.WriteAllText(unfinished, text);
                File.Move(unfinished, path, overwrite: true);
            }
            catch (Exception e) when (e is JsonException or UnauthorizedAccessException)
            {
                throw new IOException(e.Message, e);
            }
        }
    }

    internal static string Set(string text, string[] path, JsonNode? value)
    {
        var json = Encoding.UTF8.GetBytes(text);
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        reader.Read();
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("The file does not start with {.");
        var level = 0;
        var inside = (int)reader.BytesConsumed;
        var empty = true;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            empty = false;
            var wanted = string.Equals(reader.GetString(), path[level], StringComparison.OrdinalIgnoreCase);
            reader.Read();
            if (wanted && level < path.Length - 1 && reader.TokenType == JsonTokenType.StartObject)
            {
                level++;
                inside = (int)reader.BytesConsumed;
                empty = true;
                continue;
            }
            var start = (int)reader.TokenStartIndex;
            reader.Skip();
            if (wanted) return Replace(start, (int)reader.BytesConsumed, Format(Nest(level + 1), level + 1));
        }
        // Not there yet. Right after the brace is the one place where no comma or comment can be in the way.
        var line = $"\n{Indent(level + 1)}{JsonSerializer.Serialize(path[level], Indented)}: {Format(Nest(level + 1), level + 1)}{(empty ? "" : ",")}";
        return Replace(inside, inside, line);

        // What is missing of the path, around the value.
        JsonNode? Nest(int from)
        {
            var node = value?.DeepClone();
            for (var i = path.Length - 1; i >= from; i--) node = new JsonObject { [path[i]] = node };
            return node;
        }

        string Replace(int start, int end, string replacement)
        {
            if (text.Contains("\r\n")) replacement = replacement.Replace("\n", "\r\n");
            return Encoding.UTF8.GetString(json, 0, start) + replacement + Encoding.UTF8.GetString(json, end, json.Length - end);
        }
    }

    private static string Format(JsonNode? value, int level) =>
        (value?.ToJsonString(Indented) ?? "null").ReplaceLineEndings("\n").Replace("\n", "\n" + Indent(level));

    private static string Indent(int level) => new(' ', level * 2);
}
