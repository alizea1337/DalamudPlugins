using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MitReminder.Logic;

internal static class Exchange
{
    public const int Limit = 512 * 1024;
    internal static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // Plain UTF-8 files and clipboard text only.
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        MaxDepth = 12
    };

    public static Plan Read(string text)
    {
        CheckSize(text);
        try
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            // Even optional properties must have a value when present. Includes elements and map values.
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = Options.MaxDepth });
            while (reader.Read())
                if (reader.TokenType == JsonTokenType.Null)
                    throw new InvalidDataException("Omit unknown fields instead of using null.");

            var plan = JsonSerializer.Deserialize<Plan>(bytes, Options)
                ?? throw new InvalidDataException("Expected a MitReminder profile.");
            PlanRules.Check(plan);
            return plan;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Invalid profile JSON near line {ex.LineNumber + 1}. Check field names, values and duplicates.", ex);
        }
    }

    public static string Write(Plan plan)
    {
        PlanRules.Check(plan);
        var text = JsonSerializer.Serialize(plan, Options);
        CheckSize(text);
        return text;
    }

    public static void CheckSize(string text)
    {
        if (text.Length > Limit || Encoding.UTF8.GetByteCount(text) > Limit)
            throw new InvalidDataException("Use at most 512 KiB of UTF-8 text.");
    }
}
