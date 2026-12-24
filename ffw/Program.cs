using ffw.Data;
using ffw.Services;
using ffw.Services.Haustechnik;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Die Verbindungszeichenfolge 'DefaultConnection' ist nicht konfiguriert.");

// Add services to the container.
builder.Services.AddRazorPages();

builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddSingleton<FotoSpeicher>();
builder.Services.AddSingleton<DokumentSpeicher>();
builder.Services.AddScoped<LoeschspielBestenliste>();

// Private Haustechnik (Wärmepumpe und PV per Modbus).
var haustechnik = builder.Configuration.GetSection("Haustechnik");
builder.Services.Configure<HaustechnikEinstellungen>(haustechnik);
builder.Services.AddSingleton<HaustechnikDienst>();
builder.Services.AddHostedService(dienste => dienste.GetRequiredService<HaustechnikDienst>());

// Nach dem HaustechnikDienst eintragen: Beim Beenden stoppt dann zuerst der Zeitplan und kann keine Ladung mehr starten.
builder.Services.AddSingleton<IWarmwasserProfilSpeicher, WarmwasserProfilSpeicher>();
builder.Services.AddSingleton<WarmwasserplanDienst>();
builder.Services.AddHostedService(dienste => dienste.GetRequiredService<WarmwasserplanDienst>());

builder.Services.AddSingleton<HaustechnikAufzeichnung>();
builder.Services.AddHostedService(dienste => dienste.GetRequiredService<HaustechnikAufzeichnung>());

// Anmeldung per E-Mail und Passwort. Es gibt bewusst keine Registrierung:
// Benutzer werden nur über Admin:Email / Admin:Password angelegt (siehe DatenbankInitialisierer).
builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
builder.Services
    .AddIdentityCore<IdentityUser>(options =>
    {
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = 10;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddRoles<IdentityRole>()                       // Rechtegruppen (Admin, Redakteur, Mitglied, Haustechnik)
    .AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders()                     // u. a. Authenticator-App (TOTP) für die Zwei-Faktor-Anmeldung
    .AddErrorDescriber<DeutscheIdentityFehler>();

// Jedes Recht ist eine Policy. Die Rechte hängen als Claims an den Rollen (siehe DatenbankInitialisierer).
builder.Services.AddAuthorization(options =>
{
    foreach (var recht in Rechte.Alle.Where(r => r != HaustechnikZugriff.Policy))
    {
        options.AddPolicy(recht, policy => policy
            .RequireAuthenticatedUser()
            .RequireClaim(Rechte.ClaimTyp, recht));
    }

    options.AddPolicy(HaustechnikZugriff.Policy, policy => policy
        .RequireAssertion(kontext =>
            (kontext.User.Identity?.IsAuthenticated == true && HaustechnikZugriff.Erlaubt(kontext.User, haustechnik["Benutzer"]))
            || (kontext.Resource is HttpContext anfrage && LokalerZugang.IstLokal(anfrage))));
});

// Das Login-Cookie wird jede Minute (statt nur alle 30 Minuten) gegen die Datenbank geprüft und dabei neu aufgebaut.
// So wirken geänderte Gruppen und Rechte, Sperren, gelöschte Benutzer und neue Passwörter nach spätestens einer Minute.
// Bei jeder Anfrage zu prüfen wäre unnötig teuer, denn die Prüfung läuft auch für jede CSS-, JS- und Bilddatei.
builder.Services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.FromMinutes(1));

// Die Schlüssel für Login-Cookies und Antiforgery-Token müssen einen Neustart/Deploy des Containers überleben,
// sonst wären nach jedem Deploy alle angemeldeten Benutzer abgemeldet. Der Pfad liegt in einem Docker-Volume.
builder.Services.AddDataProtection()
    .SetApplicationName("ffw")
    .PersistKeysToFileSystem(new DirectoryInfo(
        builder.Configuration["DataProtection:Pfad"]
        ?? Path.Combine(builder.Environment.ContentRootPath, "data", "keys")));

// Hinter dem Reverse Proxy sieht die Anwendung nur HTTP. Deshalb wird das Secure-Flag
// des Login-Cookies in Produktion immer gesetzt statt vom Request abgeleitet. Für das Antiforgery-Cookie
// ist das nicht möglich (es wirft bei Always eine Exception, wenn die Anfrage selbst kein HTTPS ist).
var cookieSecurePolicy = builder.Environment.IsDevelopment()
    ? CookieSecurePolicy.SameAsRequest
    : CookieSecurePolicy.Always;

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/anmelden";
    // Eine eigene Seite, sonst würde ein angemeldeter Benutzer ohne Recht zwischen Anmeldung und Zielseite hin- und herlaufen.
    options.AccessDeniedPath = "/kein-zugriff";
    options.Cookie.Name = "ffw.auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = cookieSecurePolicy;
    options.ExpireTimeSpan = TimeSpan.FromDays(14);
    options.SlidingExpiration = true;
});

builder.Services.AddAntiforgery(options => options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest);

var app = builder.Build();

await DatenbankInitialisierer.InitialisierenAsync(app.Services, app.Configuration, app.Logger);

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

// Über den lokalen Port gibt es nur die Haustechnik. Muss vor dem Routing stehen.
app.UseLokalerZugang(haustechnik.GetValue<int?>(nameof(HaustechnikEinstellungen.LokalerPort)));

app.UseWhen(context => !LokalerZugang.IstLokal(context), zweig => zweig.UseHttpsRedirection());

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();
app.MapRazorPages()
   .WithStaticAssets();

// Bestenliste des Löschspiels (öffentlich, wie die Seite /loeschspiel).
app.MapLoeschspielBestenliste();

// Fotos sehen nur angemeldete Benutzer mit dem Recht Fotos.Lesen. Auch die Bilddateien selbst sind geschützt,
// sonst käme man mit einem weitergegebenen Link ohne Anmeldung an sie heran. Die Dateinamen sind zufällige GUIDs und
// ändern sich nie, daher darf der Browser sie dauerhaft zwischenspeichern, Proxys aber nicht (private).
var fotoSpeicher = app.Services.GetRequiredService<FotoSpeicher>();
app.MapGet("/fotos/bild/{id:guid}", (Guid id, HttpContext context) => FotoDatei(context, fotoSpeicher.PfadGross(id)))
   .RequireAuthorization(Rechte.FotosLesen);
app.MapGet("/fotos/vorschau/{id:guid}", (Guid id, HttpContext context) => FotoDatei(context, fotoSpeicher.PfadVorschau(id)))
   .RequireAuthorization(Rechte.FotosLesen);

// Dokumente sehen nur angemeldete Benutzer mit dem Recht Dokumente.Lesen (auch beim direkten Link auf die Datei).
// Der Dateiname beim Download ist der ursprüngliche Name. PDFs öffnen sich im Browser, alles andere wird heruntergeladen.
var dokumentSpeicher = app.Services.GetRequiredService<DokumentSpeicher>();
app.MapGet("/dokumente/datei/{id:guid}", async (Guid id, AppDbContext db, HttpContext context, CancellationToken ct) =>
{
    var dokument = await db.Dokumente.AsNoTracking()
        .Where(d => d.DateiId == id)
        .Select(d => new { d.Name })
        .FirstOrDefaultAsync(ct);
    var typ = dokument is null ? null : DokumentSpeicher.TypFuer(dokument.Name);
    var pfad = dokumentSpeicher.Pfad(id);
    if (dokument is null || typ is null || !File.Exists(pfad))
    {
        return Results.NotFound();
    }

    var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue(typ.ImBrowserAnzeigen ? "inline" : "attachment");
    disposition.SetHttpFileName(dokument.Name);
    context.Response.Headers.ContentDisposition = disposition.ToString();
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers.CacheControl = "private, max-age=3600";
    return Results.File(pfad, typ.ContentType, enableRangeProcessing: true);
})
.RequireAuthorization(Rechte.DokumenteLesen);

app.Run();

static IResult FotoDatei(HttpContext context, string pfad)
{
    if (!File.Exists(pfad))
    {
        return Results.NotFound();
    }

    context.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    return Results.File(pfad, "image/jpeg");
}

// Macht die Klasse Program für die Integrationstests (WebApplicationFactory) sichtbar.
public partial class Program { }
