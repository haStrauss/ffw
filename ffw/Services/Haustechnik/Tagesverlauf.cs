using System.Text.Json;
using ffw.Data;
using Microsoft.EntityFrameworkCore;

namespace ffw.Services.Haustechnik;

/// <summary>Summen eines Tages. Energie in kWh, null wenn es dafür keine Messwerte gibt.</summary>
public sealed record Tagessummen
{
    // Laufzeiten der Wärmepumpe
    public TimeSpan Waermespeicher { get; init; }
    public TimeSpan Warmwasser { get; init; }
    public TimeSpan Abtauen { get; init; }
    public TimeSpan Kuehlen { get; init; }

    /// <summary>Alles zusammen, also alle Zeiten, in denen die Betriebsart nicht "aus" war.</summary>
    public TimeSpan Laufzeit { get; init; }

    public double? PvErzeugung { get; init; }
    public double? Netzbezug { get; init; }
    public double? Einspeisung { get; init; }
    public double? BatterieGeladen { get; init; }
    public double? BatterieEntladen { get; init; }
    public double? Verbrauch { get; init; }
    public double? VerbrauchWaermepumpe { get; init; }

    /// <summary>Verbrauch ohne Wärmepumpe.</summary>
    public double? VerbrauchHaus
        => Verbrauch is { } gesamt && VerbrauchWaermepumpe is { } waermepumpe ? Math.Max(0, gesamt - waermepumpe) : null;

    /// <summary>So lange fehlen Werte der Wärmepumpe. Die Laufzeiten sind dann zu niedrig.</summary>
    public TimeSpan WaermepumpeFehlt { get; init; }

    /// <summary>So lange fehlen Werte der PV-Anlage. Der Verbrauch ist dann zu niedrig.</summary>
    public TimeSpan PvFehlt { get; init; }
}

/// <summary>Wertet die aufgezeichneten Messungen eines Tages (0 bis 24 Uhr deutscher Zeit) aus.</summary>
public sealed class Tagesverlauf
{
    // Eine Messung gilt bis zur nächsten. Kommt so lange keine, war die Aufzeichnung unterbrochen.
    private static readonly TimeSpan MaxLuecke = TimeSpan.FromMinutes(3);

    // Die Kurven zeigen Mittelwerte über so viele Minuten, sonst wären sie auf dem Handy nicht lesbar.
    private const int Schritt = 5;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly DateTimeOffset _beginn, _ende;
    private readonly HaustechnikMessung? _davor, _danach;
    private readonly List<(HaustechnikMessung Messung, TimeSpan Dauer)> _messungen;

    /// <param name="messungen">Alle Messungen des Tages, die älteste zuerst.</param>
    /// <param name="jetzt">Am laufenden Tag fehlt nur, was bis jetzt nicht aufgezeichnet wurde.</param>
    /// <param name="davor">Letzte Messung mit Zählerständen vor diesem Tag, falls es eine gibt.</param>
    /// <param name="danach">Erste Messung mit Zählerständen nach diesem Tag, falls es eine gibt.</param>
    public Tagesverlauf(
        DateOnly tag, IReadOnlyList<HaustechnikMessung> messungen, DateTimeOffset jetzt,
        HaustechnikMessung? davor = null, HaustechnikMessung? danach = null)
    {
        (_davor, _danach) = (davor, danach);
        (_beginn, _ende) = Grenzen(tag);
        _messungen = messungen.Select((m, i) =>
        {
            var naechste = i + 1 < messungen.Count ? messungen[i + 1].Zeit : _ende;
            var dauer = naechste - m.Zeit;
            return (m, dauer <= MaxLuecke ? dauer : HaustechnikAufzeichnung.Abstand);
        }).ToList();

        var vergangen = (jetzt < _ende ? jetzt : _ende) - _beginn;
        Summen = new()
        {
            Waermespeicher = Zeit(m => m.Betriebsart == HaustechnikDienst.BetriebsartHeizen),
            Warmwasser = Zeit(m => m.Betriebsart == HaustechnikDienst.BetriebsartWarmwasser),
            Abtauen = Zeit(m => m.Betriebsart == HaustechnikDienst.BetriebsartAbtauen),
            Kuehlen = Zeit(m => m.Betriebsart == HaustechnikDienst.BetriebsartKuehlen),
            Laufzeit = Zeit(m => m.Betriebsart is not null and not 0),
            PvErzeugung = Zaehler(m => m.ZaehlerPv) ?? Energie(m => m.PvLeistung),
            Netzbezug = Zaehler(m => m.ZaehlerBezug) ?? Energie(m => Positiv(m.NetzLeistung)),
            Einspeisung = Zaehler(m => m.ZaehlerEinspeisung) ?? Energie(m => Positiv(-m.NetzLeistung)),
            BatterieGeladen = Zaehler(m => m.ZaehlerBatterieGeladen) ?? Energie(m => Positiv(-m.BatterieLeistung)),
            BatterieEntladen = Zaehler(m => m.ZaehlerBatterieEntladen) ?? Energie(m => Positiv(m.BatterieLeistung)),
            Verbrauch = Energie(m => m.Verbrauch),
            VerbrauchWaermepumpe = Energie(m => m.WaermepumpeLeistung),
            WaermepumpeFehlt = Fehlend(vergangen, m => m.Betriebsart is not null),
            PvFehlt = Fehlend(vergangen, m => m.Verbrauch is not null)
        };
    }

    /// <summary>Wertet die aufgezeichneten Messungen eines Tages aus der Datenbank aus.</summary>
    public static async Task<Tagesverlauf> LadenAsync(AppDbContext db, DateOnly tag, DateTimeOffset jetzt, CancellationToken ct)
    {
        var (von, bis) = Grenzen(tag);
        var messungen = await db.HaustechnikMessungen.AsNoTracking()
            .Where(m => m.Zeit >= von && m.Zeit < bis)
            .OrderBy(m => m.Zeit)
            .ToListAsync(ct);

        // Für die Zählerstände um Mitternacht. Über eine Lücke von mehr als einer Woche wird nichts verteilt.
        var mitZaehler = db.HaustechnikMessungen.AsNoTracking().Where(m => m.ZaehlerPv > 0);
        var (fruehestens, spaetestens) = (von.AddDays(-7), bis.AddDays(7));
        var davor = await mitZaehler.Where(m => m.Zeit < von && m.Zeit >= fruehestens).OrderByDescending(m => m.Zeit).FirstOrDefaultAsync(ct);
        var danach = await mitZaehler.Where(m => m.Zeit >= bis && m.Zeit < spaetestens).OrderBy(m => m.Zeit).FirstOrDefaultAsync(ct);
        return new(tag, messungen, jetzt, davor, danach);
    }

    public Tagessummen Summen { get; }

    public bool IstLeer => _messungen.Count == 0;

    /// <summary>Beginn und Ende des Tages in UTC. Bei der Zeitumstellung liegen dazwischen 23 oder 25 Stunden.</summary>
    public static (DateTimeOffset Beginn, DateTimeOffset Ende) Grenzen(DateOnly tag)
        => (Warmwasserplan.Tagesbeginn(tag), Warmwasserplan.Tagesbeginn(tag.AddDays(1)));

    /// <summary>Daten für die Diagramme (haustechnik-verlauf.js): Minuten zählen ab Tagesbeginn, Leistungen sind in kW.</summary>
    public string DiagrammJson => JsonSerializer.Serialize(new
    {
        beginn = _beginn.ToUnixTimeMilliseconds(),
        laenge = (int)(_ende - _beginn).TotalMinutes,
        schritt = Schritt,
        betrieb = Abschnitte().Select(a => new[] { a.Von, a.Bis, a.Betriebsart }),
        pv = Kurve(m => m.PvLeistung),
        netz = Kurve(m => m.NetzLeistung),
        batterie = Kurve(m => m.BatterieLeistung),
        verbrauch = Kurve(m => m.Verbrauch),
        waermepumpe = Kurve(m => m.WaermepumpeLeistung)
    }, Json);

    /// <summary>Zeiten gleicher Betriebsart am Stück, in Minuten ab Tagesbeginn. Ohne Messwerte gibt es keinen Abschnitt.</summary>
    public IReadOnlyList<(double Von, double Bis, int Betriebsart)> Abschnitte()
    {
        var abschnitte = new List<(double Von, double Bis, int Betriebsart)>();
        foreach (var (messung, dauer) in _messungen)
        {
            if (messung.Betriebsart is not { } art)
            {
                continue;
            }

            var von = Math.Round((messung.Zeit - _beginn).TotalMinutes, 1);
            var bis = Math.Round((messung.Zeit + dauer - _beginn).TotalMinutes, 1);
            if (abschnitte.Count > 0 && abschnitte[^1] is var letzter && letzter.Betriebsart == art && letzter.Bis >= von)
            {
                abschnitte[^1] = letzter with { Bis = bis };
            }
            else
            {
                abschnitte.Add((von, bis, art));
            }
        }

        return abschnitte;
    }

    private static double? Positiv(double? wert) => wert is { } zahl ? Math.Max(0, zahl) : null;

    private TimeSpan Zeit(Func<HaustechnikMessung, bool> bedingung)
        => _messungen.Where(m => bedingung(m.Messung)).Aggregate(TimeSpan.Zero, (summe, m) => summe + m.Dauer);

    private TimeSpan Fehlend(TimeSpan vergangen, Func<HaustechnikMessung, bool> vorhanden)
        => vergangen - Zeit(vorhanden) is var fehlt && fehlt > TimeSpan.Zero ? fehlt : TimeSpan.Zero;

    /// <summary>
    /// Unterschied der Zählerstände von Mitternacht bis Mitternacht. Stimmt auch, wenn dazwischen Messungen fehlen. Fehlen sie
    /// über Mitternacht, verteilt sich der Verbrauch in der Lücke gleichmäßig auf beide Tage.
    /// </summary>
    private double? Zaehler(Func<HaustechnikMessung, double?> stand)
    {
        // Ein Zählerstand von 0 ist ein Aussetzer des Wechselrichters. Als Anfang des Tages ergäbe er den ganzen Zähler als Tageswert.
        double? Gueltig(HaustechnikMessung? messung) => messung is not null && stand(messung) is > 0 and var wert ? wert : null;

        var gueltige = _messungen.Select(m => m.Messung).Where(m => Gueltig(m) is not null).ToList();
        if (gueltige.Count == 0)
        {
            return null;
        }

        // Stand um Mitternacht zwischen zwei Messungen. Null, wenn eine fehlt oder der Zähler dazwischen zurückgesetzt wurde.
        double? StandUm(DateTimeOffset mitternacht, HaustechnikMessung? vorher, HaustechnikMessung? nachher)
            => Gueltig(vorher) is { } alt && Gueltig(nachher) is { } neu && neu >= alt
                ? alt + (neu - alt) * ((mitternacht - vorher!.Zeit) / (nachher!.Zeit - vorher.Zeit))
                : null;

        var anfang = StandUm(_beginn, _davor, gueltige[0]) ?? Gueltig(gueltige[0])!.Value;
        var ende = StandUm(_ende, gueltige[^1], _danach) ?? Gueltig(gueltige[^1])!.Value;
        return Math.Max(0, ende - anfang);
    }

    /// <summary>Aus der Leistung in W summierte Energie in kWh.</summary>
    private double? Energie(Func<HaustechnikMessung, double?> leistung)
    {
        var werte = _messungen.Where(m => leistung(m.Messung) is not null).ToList();
        return werte.Count == 0 ? null : werte.Sum(m => leistung(m.Messung)!.Value * m.Dauer.TotalHours) / 1000;
    }

    private double?[] Kurve(Func<HaustechnikMessung, double?> leistung)
    {
        var werte = _messungen.ToLookup(m => (int)((m.Messung.Zeit - _beginn).TotalMinutes / Schritt), m => leistung(m.Messung));
        return Enumerable.Range(0, (int)(_ende - _beginn).TotalMinutes / Schritt)
            .Select(i => werte[i].Average() is { } mittel ? Math.Round(mittel / 1000, 2) : (double?)null)
            .ToArray();
    }
}
