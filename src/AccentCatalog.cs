namespace AI.Shared;

/// <summary>Shared source keeps the domain and wire contracts independent.
/// Swatches in picker order with OKLab a/b coordinates for hue and chroma separation.</summary>
internal static class AccentCatalog
{
    internal static readonly IReadOnlyDictionary<string, (double A, double B)> Coordinates =
        new Dictionary<string, (double, double)>
        {
            ["blue"] = (-0.0418, -0.1491),
            ["sky"] = (-0.0600, -0.0899),
            ["cyan"] = (-0.0794, -0.0596),
            ["teal"] = (-0.0806, -0.0408),
            ["mint"] = (-0.1055, 0.0134),
            ["green"] = (-0.1082, 0.0322),
            ["lime"] = (-0.0797, 0.1150),
            ["yellow"] = (0.0002, 0.1164),
            ["amber"] = (0.0368, 0.1103),
            ["orange"] = (0.0948, 0.1155),
            ["coral"] = (0.1330, 0.0857),
            ["rose"] = (0.1866, 0.0331),
            ["pink"] = (0.2025, -0.0476),
            ["fuchsia"] = (0.1794, -0.1312),
            ["purple"] = (0.1226, -0.1518),
            ["indigo"] = (0.0472, -0.2195),
        };

    internal static readonly IReadOnlyList<string> Names = Array.AsReadOnly(Coordinates.Keys.ToArray());
}
