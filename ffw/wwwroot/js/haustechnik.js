// Aktualisiert die Werte alle 30 Sekunden und auf Knopfdruck, ohne die ganze Seite neu zu laden.
// Ohne JavaScript lädt der Knopf einfach die Seite neu.
(() => {
    const INTERVALL = 30_000;
    const formular = document.getElementById('ht-aktualisieren');
    const knopf = formular.querySelector('button');
    const stand = document.getElementById('ht-stand');
    let zeitgeber;
    let laeuft = false;

    function standZeigen() {
        stand.classList.remove('ht-fehler');
        stand.textContent = `Stand ${new Date().toLocaleTimeString('de-DE')}, aktualisiert sich alle 30 Sekunden`;
    }

    function planen() {
        clearTimeout(zeitgeber);
        zeitgeber = setTimeout(aktualisieren, INTERVALL);
    }

    async function aktualisieren() {
        // Im Hintergrund nicht abfragen, das schont Wärmepumpe und Wechselrichter.
        if (laeuft || document.hidden) {
            return;
        }

        laeuft = true;
        clearTimeout(zeitgeber);
        knopf.disabled = true;
        try {
            const antwort = await fetch(location.pathname, { cache: 'no-store', signal: AbortSignal.timeout(20_000) });
            if (antwort.redirected) {
                // Anmeldung abgelaufen: Seite neu laden, das führt zur Anmeldung.
                location.assign(location.pathname);
                return;
            }
            if (!antwort.ok) {
                throw new Error(`HTTP ${antwort.status}`);
            }

            const neu = new DOMParser().parseFromString(await antwort.text(), 'text/html');
            for (const bereich of document.querySelectorAll('[data-live]')) {
                const ersatz = neu.querySelector(`[data-live="${bereich.dataset.live}"]`);
                if (ersatz) {
                    bereich.replaceChildren(...ersatz.childNodes);
                }
            }
            standZeigen();
        } catch {
            stand.classList.add('ht-fehler');
            stand.textContent = 'Aktualisierung fehlgeschlagen, die angezeigten Werte sind veraltet. Neuer Versuch in 30 Sekunden.';
        } finally {
            laeuft = false;
            knopf.disabled = false;
            planen();
        }
    }

    formular.addEventListener('submit', ereignis => {
        ereignis.preventDefault();
        aktualisieren();
    });

    // Beim Zurückkehren in den Tab sofort frische Werte holen.
    document.addEventListener('visibilitychange', () => {
        if (!document.hidden) {
            aktualisieren();
        }
    });

    standZeigen();
    planen();
})();
