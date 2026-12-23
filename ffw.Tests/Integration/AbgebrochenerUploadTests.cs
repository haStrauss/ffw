using System.Security.Claims;
using System.Text;
using ffw.Data;
using ffw.Pages;
using ffw.Services;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace ffw.Tests.Integration;

/// <summary>Scheitert ein Upload mittendrin, dürfen die schon abgelegten Dateien nicht ohne Datenbank-Eintrag liegen bleiben.</summary>
[Collection(AnwendungCollection.Name)]
public class AbgebrochenerUploadTests(AnwendungFixture app)
{
    [Fact]
    public async Task Fotos_werden_wieder_entfernt()
    {
        using var scope = app.Anwendung.Services.CreateScope();
        var verzeichnis = scope.ServiceProvider.GetRequiredService<FotoSpeicher>().Verzeichnis;
        var vorher = Directory.GetFiles(verzeichnis).Length;
        using var bild = new Image<Rgb24>(20, 20);
        using var png = new MemoryStream();
        bild.SaveAsPng(png);

        await Assert.ThrowsAsync<IOException>(() => Seite<FotosModel>(scope, Rechte.FotosBearbeiten).OnPostUploadAsync(
            null, "Abbruch", [new Datei("gut.png", png.ToArray()), new Datei("kaputt.png", null)], default));

        Assert.Equal(vorher, Directory.GetFiles(verzeichnis).Length);
    }

    [Fact]
    public async Task Dokumente_werden_wieder_entfernt()
    {
        using var scope = app.Anwendung.Services.CreateScope();
        var verzeichnis = scope.ServiceProvider.GetRequiredService<DokumentSpeicher>().Verzeichnis;
        var vorher = Directory.GetFiles(verzeichnis).Length;

        await Assert.ThrowsAsync<IOException>(() => Seite<DokumenteModel>(scope, Rechte.DokumenteBearbeiten).OnPostUploadAsync(
            null, "Abbruch", [new Datei("gut.txt", Encoding.UTF8.GetBytes("Hallo")), new Datei("kaputt.txt", null)], default));

        Assert.Equal(vorher, Directory.GetFiles(verzeichnis).Length);
    }

    private static T Seite<T>(IServiceScope scope, string recht) where T : PageModel
    {
        var seite = ActivatorUtilities.CreateInstance<T>(scope.ServiceProvider);
        seite.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext
            {
                RequestServices = scope.ServiceProvider,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(Rechte.ClaimTyp, recht)], "Test"))
            }
        };
        return seite;
    }

    /// <summary>Eine hochgeladene Datei. Ohne Inhalt scheitert das Lesen, wie bei einem Fehler auf der Platte.</summary>
    private sealed class Datei(string name, byte[]? inhalt) : IFormFile
    {
        public string ContentType => "application/octet-stream";
        public string ContentDisposition => "";
        public IHeaderDictionary Headers { get; } = new HeaderDictionary();
        public long Length => inhalt?.Length ?? 1;
        public string Name => "dateien";
        public string FileName => name;

        public Stream OpenReadStream() => inhalt is null ? throw new IOException("Lesefehler") : new MemoryStream(inhalt);

        public void CopyTo(Stream target) => OpenReadStream().CopyTo(target);

        public Task CopyToAsync(Stream target, CancellationToken cancellationToken = default)
            => OpenReadStream().CopyToAsync(target, cancellationToken);
    }
}
