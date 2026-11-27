// Possible spawn points of hunt marks (B, A and S ranks), per zone.
//
// Data: HuntHelper's SpawnPointData.json by imaginary-png, MIT licence
// (Plugin/Data/HuntSpawnPoints.LICENSE). Positions are in-game map coordinates.
// The client does not know these points: they are community sightings.

using System.Numerics;
using System.Reflection;
using System.Text.Json;

namespace GuideFFXIVTerminal;

internal sealed record HuntSpawnPoint(uint TerritoryId, Vector2 MapPosition, bool B, bool A, bool S);

internal static class HuntSpawns
{
    private const string Resource = "GuideFFXIVTerminal.HuntSpawnPoints.json";
    private static readonly Lazy<ILookup<uint, HuntSpawnPoint>> Points = new(Load);

    /// <summary>Spawn points of a zone where a mark of the given rank (B, A or S) can appear.</summary>
    internal static IEnumerable<HuntSpawnPoint> For(uint territoryId, char rank) =>
        Points.Value[territoryId].Where(point => rank switch { 'S' => point.S, 'A' => point.A, _ => point.B });

    private static ILookup<uint, HuntSpawnPoint> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Resource);
        if (stream is null)
            return Array.Empty<HuntSpawnPoint>().ToLookup(point => point.TerritoryId);
        using var document = JsonDocument.Parse(stream);
        var points = new List<HuntSpawnPoint>();
        foreach (var zone in document.RootElement.EnumerateArray())
        {
            if (!zone.TryGetProperty("MapID", out var id) || !id.TryGetUInt32(out var territory) ||
                !zone.TryGetProperty("Positions", out var positions) || positions.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var position in positions.EnumerateArray())
            {
                if (!position.TryGetProperty("X", out var x) || !position.TryGetProperty("Y", out var y))
                    continue;
                bool Flag(string name) => position.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
                points.Add(new HuntSpawnPoint(territory, new Vector2(x.GetSingle(), y.GetSingle()), Flag("B"), Flag("A"), Flag("S")));
            }
        }
        return points.ToLookup(point => point.TerritoryId);
    }
}
