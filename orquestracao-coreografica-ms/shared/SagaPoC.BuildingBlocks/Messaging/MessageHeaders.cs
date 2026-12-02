using System.Text;

namespace SagaPoC.BuildingBlocks.Messaging;

/// <summary>Headers AMQP usados pela política de retry e utilitários para lê-los/copiá-los.</summary>
internal static class MessageHeaders
{
    public const string RetryCount = "x-retry-count";
    public const string LastError = "x-last-error";

    private const int MaxErrorLength = 500;

    public static Dictionary<string, object?> CopyOf(IDictionary<string, object?>? headers) =>
        headers is null ? [] : new Dictionary<string, object?>(headers);

    public static string TruncateError(string error) =>
        error.Length > MaxErrorLength ? error[..MaxErrorLength] : error;

    public static Guid ParseGuidOrNew(string? value) => Guid.TryParse(value, out var id) ? id : Guid.NewGuid();

    public static Guid ParseGuidOrEmpty(string? value) => Guid.TryParse(value, out var id) ? id : Guid.Empty;

    public static int ReadInt(IDictionary<string, object?>? headers, string key)
    {
        if (headers is null || !headers.TryGetValue(key, out var value) || value is null) return 0;
        return value switch
        {
            int i => i,
            long l => (int)l,
            byte[] b when int.TryParse(Encoding.UTF8.GetString(b), out var parsed) => parsed,
            _ => 0,
        };
    }
}
