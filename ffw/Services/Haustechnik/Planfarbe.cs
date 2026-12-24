using ffw.Data;

namespace ffw.Services.Haustechnik;

/// <summary>Farbe, die einen Zeitplan kennzeichnet. In der Datenbank steht die Kennung.</summary>
public sealed record Planfarbe(string Kennung, string Name, string Hex)
{
    /// <summary>Grün gehört fest dem Haus.</summary>
    public static readonly Planfarbe Haus = new(WarmwasserProfil.HausFarbe, "Grün", "#6b9a2f");

    /// <summary>Farben zum Aussuchen. Sie sind untereinander, vom Grün des Hauses und vom Grau freier Stunden gut zu unterscheiden.</summary>
    public static readonly IReadOnlyList<Planfarbe> Waehlbar =
    [
        new("blau", "Blau", "#1f77c9"),
        new("orange", "Orange", "#ef7d00"),
        new("lila", "Lila", "#7b3fa0"),
        new("rot", "Rot", "#c62828"),
        new("gelb", "Gelb", "#efbf04"),
        new("tuerkis", "Türkis", "#12a5a0"),
        new("rosa", "Rosa", "#e4609f"),
        new("braun", "Braun", "#7a4a26"),
        new("dunkelblau", "Dunkelblau", "#1c2f73"),
        new("schwarz", "Schwarz", "#2b2b2b")
    ];

    public static string HexVon(string kennung)
        => Waehlbar.Append(Haus).FirstOrDefault(f => f.Kennung == kennung)?.Hex ?? "#8a96a3";
}
