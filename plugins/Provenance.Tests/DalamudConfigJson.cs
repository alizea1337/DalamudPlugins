using Newtonsoft.Json;

namespace Provenance.Tests;

internal static class DalamudConfigJson
{
    // PluginConfigurations.SerializeConfig writes object metadata. GetPluginConfig's typed
    // LoadForType ignores it for plugin models, which may have moved since the file was saved.
    public static T Reload<T>(T model) => Read<T>(Write(model));

    public static string Write<T>(T model) => JsonConvert.SerializeObject(model, Formatting.Indented, new JsonSerializerSettings
    {
        TypeNameHandling = TypeNameHandling.Objects,
        TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
    });

    public static T Read<T>(string json) => JsonConvert.DeserializeObject<T>(json,
        new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None })!;
}
