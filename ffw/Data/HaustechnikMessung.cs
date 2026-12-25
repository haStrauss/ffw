namespace ffw.Data;

/// <summary>
/// Eine aufgezeichnete Messung von Wärmepumpe und PV-Anlage, etwa vier pro Minute (siehe
/// <see cref="ffw.Services.Haustechnik.HaustechnikAufzeichnung"/>). Werte, die ein Gerät nicht geliefert hat, sind null.
/// Laufzeiten ergeben sich aus Betriebsart und Verdichter, der Tagesverlauf aus den Leistungen und die Energiemenge
/// eines Tages aus dem Unterschied der Zählerstände. So fehlt auch nach einem Ausfall der Aufzeichnung nichts in der Summe.
/// </summary>
public class HaustechnikMessung
{
    public DateTimeOffset Zeit { get; set; }

    /// <summary>0 aus, 1 heizen (Wärmespeicher), 2 kühlen, 4 Warmwasser, 8 abtauen.</summary>
    public int? Betriebsart { get; set; }

    /// <summary>Status von Verdichter 1 (0 = steht).</summary>
    public int? Verdichter { get; set; }

    /// <summary>Stromaufnahme der Wärmepumpe in W.</summary>
    public double? WaermepumpeLeistung { get; set; }

    /// <summary>Wärmeleistung der Wärmepumpe in kW.</summary>
    public double? Waermeleistung { get; set; }

    // Temperaturen in °C
    public double? Aussentemperatur { get; set; }
    public double? Speichertemperatur { get; set; }
    public double? Warmwassertemperatur { get; set; }

    /// <summary>Erzeugung der PV-Anlage in W.</summary>
    public double? PvLeistung { get; set; }

    /// <summary>Netz in W: positiv = Bezug, negativ = Einspeisung.</summary>
    public double? NetzLeistung { get; set; }

    /// <summary>Batterie in W: positiv = Entladen, negativ = Laden.</summary>
    public double? BatterieLeistung { get; set; }

    /// <summary>Ladestand der Batterie in %.</summary>
    public double? BatterieStand { get; set; }

    /// <summary>Verbrauch des ganzen Hauses mit Wärmepumpe in W.</summary>
    public double? Verbrauch { get; set; }

    // Zählerstände des Wechselrichters in kWh seit der Inbetriebnahme
    public double? ZaehlerPv { get; set; }
    public double? ZaehlerBezug { get; set; }
    public double? ZaehlerEinspeisung { get; set; }
    public double? ZaehlerBatterieGeladen { get; set; }
    public double? ZaehlerBatterieEntladen { get; set; }
}
