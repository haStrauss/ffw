using ffw.Data;
using ffw.Services.Haustechnik;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ffw.Tests.Integration;

/// <summary>Die Warmwasser-Zeitpläne in der Datenbank, und wer den Zeitplan des Hauses ändern darf.</summary>
[Collection(AnwendungCollection.Name)]
public sealed class WarmwasserProfilTests(AnwendungFixture app) : IAsyncLifetime
{
    private const string Seite = "/haustechnik";

    private string AlteDatei => Path.Combine(
        app.Anwendung.Services.GetRequiredService<IConfiguration>()["Haustechnik:Speicherpfad"]!, "warmwasser-zeitplan.txt");

    private IWarmwasserProfilSpeicher Speicher => app.Anwendung.Services.GetRequiredService<IWarmwasserProfilSpeicher>();

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(AlteDatei)!);
        return Task.CompletedTask;
    }

    /// <summary>Danach ist der Zeitplan wieder leer, damit er in anderen Tests nichts startet.</summary>
    public async Task DisposeAsync()
    {
        File.Delete(AlteDatei);
        await app.Anwendung.Services.GetRequiredService<WarmwasserplanDienst>().SpeichernAsync(Warmwasserplan.Leer, default);
    }

    /// <summary>Nur eine Stunde, und zwar nicht die laufende, damit der Zeitplan während der Tests nichts startet.</summary>
    private static string EineStunde()
    {
        var plan = new string('0', Warmwasserplan.Felder).ToCharArray();
        var jetzt = Warmwasserplan.Ortszeit(DateTimeOffset.UtcNow);
        plan[(Warmwasserplan.Tag(jetzt) * Warmwasserplan.Stunden + jetzt.Hour + 48) % plan.Length] = '1';
        return new string(plan);
    }

    private Task<List<WarmwasserProfil>> ProfileAsync() => app.DatenbankAsync(db => db.WarmwasserProfile.AsNoTracking().ToListAsync());

    private Task<int> HausLoeschenAsync()
        => app.DatenbankAsync(db => db.WarmwasserProfile.Where(p => p.BenutzerId == null).ExecuteDeleteAsync());

    private Task<int> AnlegenAsync(string? benutzerId, string farbe) => app.DatenbankAsync(db =>
    {
        db.WarmwasserProfile.Add(new() { BenutzerId = benutzerId, Name = "Test", Farbe = farbe, Plan = EineStunde(), LaedtAb = 40, LaedtBis = 46 });
        return db.SaveChangesAsync();
    });

    private async Task<string> BenutzerIdAsync(string email) => (await app.BenutzerAsync(b => b.FindByEmailAsync(email)))!.Id;

    private async Task<Warmwasserplan> HausplanAsync() => (await Speicher.LadenAsync(default))[0].Plan;

    // --- Seite ---

    [Fact]
    public async Task Zu_Hause_laesst_sich_der_Zeitplan_ohne_Anmeldung_aendern()
    {
        using var client = app.LokalerClient();
        var plan = EineStunde();

        await AnwendungFixture.FormularAsync(client, Seite, "Zeitplan", ("plan", plan));

        var text = await AnwendungFixture.SeitentextAsync(client, Seite);
        Assert.Contains("Der Zeitplan wurde gespeichert.", text);
        Assert.Contains("Nächstes Zeitfenster:", text);
        Assert.Contains("Zeitplan bearbeiten", text);
        Assert.Contains($"data-plan=\"{plan}\"", text);
        Assert.Equal(plan, Assert.Single(await ProfileAsync(), p => p.BenutzerId == null).Plan);

        await AnwendungFixture.FormularAsync(client, Seite, "Zeitplan", ("plan", "111"));
        text = await AnwendungFixture.SeitentextAsync(client, Seite);
        Assert.Contains("Der Zeitplan war unvollständig.", text);
        Assert.Contains($"data-plan=\"{plan}\"", text);
    }

    [Fact]
    public async Task Angemeldet_laesst_sich_der_Zeitplan_des_Hauses_nur_ansehen()
    {
        var plan = EineStunde();
        await app.Anwendung.Services.GetRequiredService<WarmwasserplanDienst>().SpeichernAsync(Warmwasserplan.Lesen(plan)!, default);
        var client = await app.AngemeldeterClientAsync(await app.BenutzerAnlegenAsync(Rollen.Haustechnik));

        await AnwendungFixture.FormularAsync(client, Seite, "Zeitplan", ("plan", Warmwasserplan.Leer.ToString()));

        var text = await AnwendungFixture.SeitentextAsync(client, Seite);
        Assert.Contains("kann man nur zu Hause", text);
        Assert.Contains("Zeitplan ansehen", text);
        Assert.Contains($"data-plan=\"{plan}\"", text);
        Assert.Equal(plan, Assert.Single(await ProfileAsync(), p => p.BenutzerId == null).Plan);
    }

    // --- Übernahme des bisherigen Zeitplans ---

    [Fact]
    public async Task Der_bisherige_Zeitplan_wird_als_Haus_uebernommen_aber_nur_einmal()
    {
        await HausLoeschenAsync();
        var plan = EineStunde();
        await File.WriteAllLinesAsync(AlteDatei, plan.Chunk(Warmwasserplan.Stunden).Select(tag => new string(tag)));

        Assert.Equal(plan, (await HausplanAsync()).ToString());
        var haus = Assert.Single(await ProfileAsync(), p => p.BenutzerId == null);
        Assert.Equal((WarmwasserProfil.HausName, WarmwasserProfil.HausFarbe, plan), (haus.Name, haus.Farbe, haus.Plan));

        // Ab jetzt zählt nur noch die Datenbank.
        await Speicher.HausplanSpeichernAsync(Warmwasserplan.Leer, default);
        Assert.True((await HausplanAsync()).IstLeer);
    }

    [Fact]
    public async Task Ein_beschaedigter_bisheriger_Zeitplan_wird_nicht_uebernommen()
    {
        await HausLoeschenAsync();
        await File.WriteAllTextAsync(AlteDatei, "111");

        Assert.True((await HausplanAsync()).IstLeer);
    }

    [Fact]
    public async Task Alle_Zeitplaene_werden_geladen_das_Haus_zuerst()
    {
        await HausLoeschenAsync();
        var id = await BenutzerIdAsync(await app.BenutzerAnlegenAsync(Rollen.Haustechnik));
        await AnlegenAsync(id, "test-laden");

        var profile = await Speicher.LadenAsync(default);

        Assert.Null(profile[0].BenutzerId);
        Assert.Null(profile[0].Temperaturen);
        Assert.Equal(new Ladetemperaturen(40, 46), Assert.Single(profile, p => p.BenutzerId == id).Temperaturen);
        await app.BenutzerAsync(async b => await b.DeleteAsync((await b.FindByIdAsync(id))!));
    }

    // --- Tabelle ---

    [Fact]
    public async Task Haus_und_Farben_gibt_es_nur_einmal()
    {
        await Speicher.HausplanSpeichernAsync(Warmwasserplan.Leer, default);
        var id = await BenutzerIdAsync(await app.BenutzerAnlegenAsync(Rollen.Haustechnik));

        await Assert.ThrowsAsync<DbUpdateException>(() => AnlegenAsync(null, "test-haus"));
        await Assert.ThrowsAsync<DbUpdateException>(() => AnlegenAsync(id, WarmwasserProfil.HausFarbe));
    }

    [Fact]
    public async Task Mit_dem_Benutzer_verschwindet_sein_Profil()
    {
        var email = await app.BenutzerAnlegenAsync(Rollen.Haustechnik);
        var id = await BenutzerIdAsync(email);
        await AnlegenAsync(id, "test-loeschen");

        await app.BenutzerAsync(async b => await b.DeleteAsync((await b.FindByIdAsync(id))!));

        Assert.DoesNotContain(await ProfileAsync(), p => p.BenutzerId == id);
    }

    [Fact]
    public async Task In_einer_bestehenden_Datenbank_entsteht_dieselbe_Tabelle_wie_in_einer_neuen()
    {
        var neu = await AufbauAsync();
        Assert.NotEmpty(neu);

        // So sieht die Datenbank vor dem Update aus: Alles ist da, nur diese Tabelle nicht.
        await app.DatenbankAsync(db => db.Database.ExecuteSqlRawAsync("DROP TABLE \"WarmwasserProfile\""));
        await app.InitialisierenAsync();

        Assert.Equal(neu, await AufbauAsync());
    }

    /// <summary>Spalten, Indizes und Schlüssel der Tabelle als Text.</summary>
    private Task<List<string>> AufbauAsync() => app.DatenbankAsync(db => db.Database.SqlQueryRaw<string>("""
        SELECT concat_ws(' ', column_name, data_type, character_maximum_length, is_nullable, identity_generation) AS "Value"
            FROM information_schema.columns WHERE table_name = 'WarmwasserProfile'
        UNION ALL SELECT indexdef FROM pg_indexes WHERE tablename = 'WarmwasserProfile'
        UNION ALL SELECT conname || ' ' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE conrelid = '"WarmwasserProfile"'::regclass
        ORDER BY 1
        """).ToListAsync());
}
