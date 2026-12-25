using ffw.Services.Haustechnik;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static ffw.Tests.WaermepumpeAttrappe;

namespace ffw.Tests.Integration;

/// <summary>Die Aufzeichnung der Messwerte in der Datenbank, mit der <see cref="WaermepumpeAttrappe"/> als Gegenstelle.</summary>
[Collection(AnwendungCollection.Name)]
public class HaustechnikAufzeichnungTests(AnwendungFixture app)
{
    [Fact]
    public async Task Messwerte_landen_in_der_Datenbank_auch_wenn_die_PV_Anlage_fehlt()
    {
        var zeit = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
        app.Waermepumpe[Betriebsart] = HaustechnikDienst.BetriebsartWarmwasser;
        try
        {
            await app.Anwendung.Services.GetRequiredService<HaustechnikAufzeichnung>().AufzeichnenAsync(zeit, CancellationToken.None);
        }
        finally
        {
            app.Waermepumpe[Betriebsart] = 0;
        }

        var messung = await app.DatenbankAsync(db => db.HaustechnikMessungen.SingleAsync(m => m.Zeit == zeit));
        Assert.Equal(HaustechnikDienst.BetriebsartWarmwasser, messung.Betriebsart);
        Assert.Equal(32, messung.Warmwassertemperatur);
        Assert.Null(messung.PvLeistung);
    }

    [Fact]
    public async Task Die_laufende_Anwendung_zeichnet_von_selbst_auf()
    {
        var seit = DateTimeOffset.UtcNow;
        var ende = seit + 2 * HaustechnikAufzeichnung.Abstand;

        var aufgezeichnet = false;
        while (!aufgezeichnet && DateTimeOffset.UtcNow < ende)
        {
            await Task.Delay(250);
            aufgezeichnet = await app.DatenbankAsync(db => db.HaustechnikMessungen.AnyAsync(m => m.Zeit > seit));
        }

        Assert.True(aufgezeichnet);
    }

    /// <summary>Eine Kennung, die in appsettings.json fehlt oder anders heißt, fiele sonst erst bei der Auswertung auf.</summary>
    [Fact]
    public void Fuer_jeden_aufgezeichneten_Wert_ist_ein_Register_konfiguriert()
    {
        var einstellungen = app.Anwendung.Services.GetRequiredService<IOptions<HaustechnikEinstellungen>>().Value;
        var werte = einstellungen.Waermepumpe.Register.Concat(einstellungen.Pv.Register)
            .Select(r => new Messwert(r.Name, "", 1, r))
            .ToList();

        var messung = HaustechnikAufzeichnung.Messung(DateTimeOffset.UnixEpoch, werte);

        Assert.NotNull(messung);
        Assert.All(messung.GetType().GetProperties(), p => Assert.True(p.GetValue(messung) is not null, p.Name));
    }

    /// <summary>In einer bestehenden Datenbank legt der DatenbankInitialisierer die Tabelle an, nicht EnsureCreated.</summary>
    [Fact]
    public async Task Fehlende_Tabelle_wird_beim_Start_passend_angelegt()
    {
        const string spalten = """
            SELECT column_name || ' ' || data_type || ' ' || is_nullable AS "Value"
            FROM information_schema.columns WHERE table_name = 'HaustechnikMessungen'
            """;
        var vorher = await app.DatenbankAsync(db => db.Database.SqlQueryRaw<string>(spalten).ToListAsync());
        await app.DatenbankAsync(db => db.Database.ExecuteSqlRawAsync("DROP TABLE \"HaustechnikMessungen\""));

        await app.InitialisierenAsync();

        var nachher = await app.DatenbankAsync(db => db.Database.SqlQueryRaw<string>(spalten).ToListAsync());
        Assert.NotEmpty(vorher);
        Assert.Equal(vorher.Order(), nachher.Order());
    }
}
