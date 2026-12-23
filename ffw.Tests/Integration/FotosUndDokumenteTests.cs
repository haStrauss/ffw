using System.Net;
using System.Text;
using ffw.Data;
using ffw.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace ffw.Tests.Integration;

/// <summary>Hochladen, Ansehen und Löschen über die echten Formulare. Geprüft werden Datenbank und Dateien.</summary>
[Collection(AnwendungCollection.Name)]
public class FotosUndDokumenteTests(AnwendungFixture app)
{
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<< >>\nendobj\n");

    // Jeder Test benutzt einen eigenen Oberpunkt, damit sie sich nicht gegenseitig stören.
    private readonly string _oberpunkt = "Übung " + Guid.NewGuid().ToString("N");

    private static byte[] Bild()
    {
        using var bild = new Image<Rgb24>(60, 40);
        using var strom = new MemoryStream();
        bild.SaveAsPng(strom);
        return strom.ToArray();
    }

    private async Task<HttpClient> ClientAsync(string gruppe)
        => await app.AngemeldeterClientAsync(await app.BenutzerAnlegenAsync(gruppe));

    private Task<List<Guid>> FotosAsync() => app.DatenbankAsync(db => db.Fotos
        .Where(f => f.Kategorie!.Name == _oberpunkt).OrderBy(f => f.Id).Select(f => f.DateiId).ToListAsync());

    private Task<List<Dokument>> DokumenteAsync() => app.DatenbankAsync(db => db.Dokumente
        .Where(d => d.Kategorie!.Name == _oberpunkt).OrderBy(d => d.Id).ToListAsync());

    private bool FotoDateienDa(Guid id)
    {
        var speicher = app.Anwendung.Services.GetRequiredService<FotoSpeicher>();
        return File.Exists(speicher.PfadGross(id)) || File.Exists(speicher.PfadVorschau(id));
    }

    // --- Fotos ---

    [Fact]
    public async Task Hochgeladene_Fotos_sind_fuer_Mitglieder_sichtbar()
    {
        var antwort = await AnwendungFixture.HochladenAsync(
            await ClientAsync(Rollen.Redakteur), "/fotos", _oberpunkt, ("a.png", Bild()), ("b.png", Bild()));

        Assert.Equal(HttpStatusCode.Redirect, antwort.StatusCode);
        var fotos = await FotosAsync();
        Assert.Equal(2, fotos.Count);

        var mitglied = await ClientAsync(Rollen.Mitglied);
        Assert.Contains(_oberpunkt, await AnwendungFixture.SeitentextAsync(mitglied, "/fotos"));
        foreach (var pfad in new[] { "/fotos/bild/", "/fotos/vorschau/" })
        {
            var datei = await mitglied.GetAsync(pfad + fotos[0]);
            Assert.Equal(HttpStatusCode.OK, datei.StatusCode);
            Assert.Equal("image/jpeg", datei.Content.Headers.ContentType?.MediaType);
            // Der Browser darf zwischenspeichern, ein Proxy nicht: Die Bilder sind nur für Mitglieder.
            Assert.True(datei.Headers.CacheControl!.Private);
        }
    }

    [Fact]
    public async Task Gleicher_Oberpunkt_in_anderer_Schreibweise_wird_wiederverwendet()
    {
        var client = await ClientAsync(Rollen.Redakteur);

        await AnwendungFixture.HochladenAsync(client, "/fotos", _oberpunkt, ("a.png", Bild()));
        await AnwendungFixture.HochladenAsync(client, "/fotos", $"  {_oberpunkt.ToUpperInvariant()} ", ("b.png", Bild()));

        Assert.Equal(2, (await FotosAsync()).Count);
    }

    [Fact]
    public async Task Was_kein_Bild_ist_wird_gemeldet_der_Rest_gespeichert()
    {
        var client = await ClientAsync(Rollen.Redakteur);

        await AnwendungFixture.HochladenAsync(client, "/fotos", _oberpunkt, ("gut.png", Bild()), ("brief.png", Pdf));

        var text = await AnwendungFixture.SeitentextAsync(client, "/fotos");
        Assert.Contains("1 Foto wurde zu", text);
        Assert.Contains("1 Datei(en) wurden nicht übernommen", text);
        Assert.Contains("brief.png", text);
        Assert.Single(await FotosAsync());
    }

    [Fact]
    public async Task Mit_dem_letzten_Foto_verschwindet_der_Oberpunkt()
    {
        var client = await ClientAsync(Rollen.Redakteur);
        await AnwendungFixture.HochladenAsync(client, "/fotos", _oberpunkt, ("a.png", Bild()), ("b.png", Bild()));
        var fotos = await FotosAsync();

        await AnwendungFixture.FormularAsync(client, "/fotos", "Loeschen", ("dateiId", fotos[0].ToString()));
        Assert.Equal(new[] { fotos[1] }, (await FotosAsync()).ToArray());
        Assert.False(FotoDateienDa(fotos[0]));

        await AnwendungFixture.FormularAsync(client, "/fotos", "Loeschen", ("dateiId", fotos[1].ToString()));
        Assert.Contains("wurde ebenfalls entfernt.", await AnwendungFixture.SeitentextAsync(client, "/fotos"));
        Assert.False(FotoDateienDa(fotos[1]));
        Assert.False(await app.DatenbankAsync(db => db.Kategorien.AnyAsync(k => k.Name == _oberpunkt)));
    }

    // --- Dokumente ---

    [Fact]
    public async Task Hochgeladenes_Dokument_laesst_sich_unveraendert_abrufen()
    {
        var client = await ClientAsync(Rollen.Redakteur);

        await AnwendungFixture.HochladenAsync(client, "/dokumente", _oberpunkt, ("Übungsplan 2026.pdf", Pdf), ("programm.exe", Pdf));

        var text = await AnwendungFixture.SeitentextAsync(client, "/dokumente");
        Assert.Contains("1 Dokument wurde zu", text);
        Assert.Contains("programm.exe", text);
        var dokumente = await DokumenteAsync();
        Assert.Equal(new[] { "Übungsplan 2026.pdf" }, dokumente.Select(d => d.Name).ToArray());
        Assert.Equal((long)Pdf.Length, dokumente[0].Groesse);

        var datei = await (await ClientAsync(Rollen.Mitglied)).GetAsync("/dokumente/datei/" + dokumente[0].DateiId);
        Assert.Equal(Pdf, await datei.Content.ReadAsByteArrayAsync());
        Assert.Equal("Übungsplan 2026.pdf", datei.Content.Headers.ContentDisposition?.FileNameStar);
    }

    [Fact]
    public async Task Mit_dem_letzten_Dokument_verschwindet_der_Oberpunkt()
    {
        var client = await ClientAsync(Rollen.Redakteur);
        await AnwendungFixture.HochladenAsync(client, "/dokumente", _oberpunkt, ("Satzung.pdf", Pdf));
        var id = (await DokumenteAsync())[0].DateiId;

        await AnwendungFixture.FormularAsync(client, "/dokumente", "Loeschen", ("dateiId", id.ToString()));

        Assert.Contains("wurde ebenfalls entfernt.", await AnwendungFixture.SeitentextAsync(client, "/dokumente"));
        Assert.False(File.Exists(app.Anwendung.Services.GetRequiredService<DokumentSpeicher>().Pfad(id)));
        Assert.False(await app.DatenbankAsync(db => db.DokumentKategorien.AnyAsync(k => k.Name == _oberpunkt)));
    }

    // --- Für beide Seiten gleich ---

    [Theory]
    [InlineData("/fotos")]
    [InlineData("/dokumente")]
    public async Task Mitglieder_koennen_weder_hochladen_noch_loeschen(string seite)
    {
        var redakteur = await ClientAsync(Rollen.Redakteur);
        await AnwendungFixture.HochladenAsync(redakteur, seite, _oberpunkt, seite == "/fotos" ? ("a.png", Bild()) : ("a.pdf", Pdf));
        var id = seite == "/fotos" ? (await FotosAsync())[0] : (await DokumenteAsync())[0].DateiId;
        var mitglied = await ClientAsync(Rollen.Mitglied);

        await AnwendungFixture.FormularAsync(mitglied, seite, "Loeschen", ("dateiId", id.ToString()));
        Assert.Contains("Dafür fehlt die Berechtigung.", await AnwendungFixture.SeitentextAsync(mitglied, seite));
        await AnwendungFixture.HochladenAsync(mitglied, seite, _oberpunkt, seite == "/fotos" ? ("b.png", Bild()) : ("b.pdf", Pdf));
        Assert.Contains("Dafür fehlt die Berechtigung.", await AnwendungFixture.SeitentextAsync(mitglied, seite));

        Assert.Equal(1, seite == "/fotos" ? (await FotosAsync()).Count : (await DokumenteAsync()).Count);
    }

    [Theory]
    [InlineData("/fotos")]
    [InlineData("/dokumente")]
    public async Task Unvollstaendige_Uploads_werden_erklaert(string seite)
    {
        var client = await ClientAsync(Rollen.Redakteur);

        await AnwendungFixture.HochladenAsync(client, seite, "", ("a.pdf", Pdf));
        Assert.Contains("Bitte einen Oberpunkt auswählen", await AnwendungFixture.SeitentextAsync(client, seite));

        await AnwendungFixture.HochladenAsync(client, seite, new string('x', 101), ("a.pdf", Pdf));
        Assert.Contains("höchstens 100 Zeichen", await AnwendungFixture.SeitentextAsync(client, seite));

        await AnwendungFixture.HochladenAsync(client, seite, _oberpunkt);
        Assert.Contains("Bitte mindestens ein", await AnwendungFixture.SeitentextAsync(client, seite));

        await AnwendungFixture.FormularAsync(client, seite, "Loeschen", ("dateiId", Guid.NewGuid().ToString()));
        Assert.Contains("wurde nicht gefunden.", await AnwendungFixture.SeitentextAsync(client, seite));
    }
}
