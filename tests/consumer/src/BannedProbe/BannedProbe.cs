using System.Text.Json.Nodes;

namespace BannedProbe;

internal static class Batch
{
    internal static void Mutate(List<int> items)
    {
        items.InsertRange(0, [1]);
        items.RemoveRange(0, 1);
        _ = items.RemoveAll(static item => item == 0);
    }

    internal static (JsonObject, JsonArray) HandBuiltJson() => (new JsonObject(), new JsonArray());
}
