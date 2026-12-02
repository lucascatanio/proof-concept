using System.Text.Json;
using System.Text.Json.Serialization;

namespace SagaPoC.BuildingBlocks.Messaging;

/// <summary>Opções de serialização usadas por todas as mensagens trafegadas no broker.</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
