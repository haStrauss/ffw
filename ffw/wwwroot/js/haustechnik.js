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
        // Ausnahme: Während einer Warmwasserladung weiter abfragen, damit das Fertig-Signal kommt.
        if (laeuft || (document.hidden && ladung()?.zustand !== 'Laeuft')) {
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
            const fokus = document.activeElement?.id;
            for (const bereich of document.querySelectorAll('[data-live]')) {
                const ersatz = neu.querySelector(`[data-live="${bereich.dataset.live}"]`);
                if (ersatz) {
                    bereich.replaceChildren(...ersatz.childNodes);
                }
            }
            if (fokus && document.activeElement?.id !== fokus) {
                document.getElementById(fokus)?.focus();
            }
            standZeigen();
            ladungPruefen();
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

    // ---- Popups ----
    const temperaturen = document.getElementById('ht-temperaturen'); // nur zu Hause ohne Anmeldung
    const hinweis = document.getElementById('ht-hinweis');

    // Meldet den zu kleinen Abstand schon beim Eingeben, der Server prüft ihn beim Speichern noch einmal.
    for (const eingaben of document.querySelectorAll('form[data-abstand]')) {
        const { ein, aus } = eingaben.elements;
        if (ein && aus) {
            eingaben.addEventListener('input', () => {
                const abstand = Number(eingaben.dataset.abstand);
                const zuNah = ein.value !== '' && aus.value !== '' && Number(aus.value) - Number(ein.value) < abstand;
                aus.setCustomValidity(zuNah ? `„Lädt bis“ muss mindestens ${abstand} °C über „Lädt ab“ liegen.` : '');
            });
        }
    }

    // Zu Hause gibt es ein eigenes Popup für die Temperaturen des Hauses, angemeldet stehen die eigenen beim Zeitplan.
    function temperaturenOeffnen() {
        hinweis.close();
        if (!temperaturen) {
            document.getElementById('ht-zeitplan-knopf').click();
            return;
        }
        const kachel = document.getElementById('ht-warmwasser-knopf');
        const eingaben = temperaturen.querySelector('form');
        eingaben.elements.ein.value = kachel.dataset.ein ?? '';
        eingaben.elements.aus.value = kachel.dataset.aus ?? '';
        eingaben.dispatchEvent(new Event('input'));
        temperaturen.showModal();
    }

    function hinweisZeigen(titel, text) {
        document.getElementById('ht-hinweis-titel').textContent = titel;
        document.getElementById('ht-hinweis-text').textContent = text;
        hinweis.close();
        hinweis.showModal();
    }

    document.addEventListener('click', ereignis => {
        if (ereignis.target.closest('[data-temperaturen]')) {
            temperaturenOeffnen();
        } else if (ereignis.target.closest('[data-schliessen]')) {
            ereignis.target.closest('dialog').close();
        }
    });

    // Vor dem Start nachfragen. Erst der Knopf im Popup schickt den Befehl ab, und zwar nur einmal.
    const startAbfrage = document.getElementById('ht-start-abfrage');
    document.getElementById('ht-start').addEventListener('click', ereignis => {
        ereignis.preventDefault();
        startAbfrage.showModal();
    });
    startAbfrage.querySelector('form').addEventListener('submit', ereignis => {
        ereignis.submitter.disabled = true;
    });

    // Vom Server mitgeschickter Hinweis (z. B. Warmwasser ist schon warm genug).
    if (hinweis.open) {
        hinweis.close();
        hinweis.showModal();
    }

    // ---- Fertig-Signal ----
    const signalKnopf = document.getElementById('ht-signal');
    const seitentitel = document.title;
    let audio;

    // Welche Ladung lief zuletzt? Bleibt über ein Neuladen erhalten, damit das Signal genau einmal kommt.
    const merker = {
        lesen() { try { return localStorage.getItem('ht-ladung'); } catch { return this.wert; } },
        setzen(id) { this.wert = id; try { id ? localStorage.setItem('ht-ladung', id) : localStorage.removeItem('ht-ladung'); } catch { } }
    };

    function ladung() {
        return document.querySelector('[data-ladung]')?.dataset;
    }

    function ton() {
        if (audio?.state !== 'running') {
            return;
        }
        [660, 880, 1100].forEach((frequenz, i) => {
            const beginn = audio.currentTime + i * 0.35;
            const oszillator = audio.createOscillator();
            const lautstaerke = audio.createGain();
            oszillator.frequency.value = frequenz;
            lautstaerke.gain.setValueAtTime(0.3, beginn);
            lautstaerke.gain.exponentialRampToValueAtTime(0.001, beginn + 0.3);
            oszillator.connect(lautstaerke).connect(audio.destination);
            oszillator.start(beginn);
            oszillator.stop(beginn + 0.3);
        });
    }

    function ladungPruefen() {
        const stand = ladung();
        signalKnopf.hidden = stand?.zustand !== 'Laeuft';
        if (stand?.zustand === 'Laeuft') {
            merker.setzen(stand.ladung);
        } else if (merker.lesen()) {
            const beendet = stand && stand.ladung === merker.lesen();
            merker.setzen(null);
            if (beendet) {
                const titel = stand.zustand === 'Fertig' ? 'Warmwasser ist fertig' : 'Warmwasserladung beendet';
                const text = document.querySelector('[data-ladung]').textContent.trim().replace(/\s+/g, ' ');
                hinweisZeigen(titel, text);
                document.title = `✔ ${titel}`;
                ton();
                navigator.vibrate?.([300, 150, 300]);
                try {
                    if (window.Notification?.permission === 'granted') {
                        new Notification(titel, { body: text });
                    }
                } catch {
                    // Handy-Browser erlauben Mitteilungen auf diesem Weg nicht.
                }
            }
        }
    }

    hinweis.addEventListener('close', () => { document.title = seitentitel; });

    // Töne und Mitteilungen erlaubt der Browser nur nach einem Klick.
    signalKnopf.addEventListener('click', async () => {
        audio ??= new AudioContext();
        await audio.resume();
        ton();
        signalKnopf.textContent = 'Signalton ist an (nochmal testen)';
        if (window.Notification?.permission === 'default') {
            await Notification.requestPermission();
        }
    });

    ladungPruefen();

    // Beim Zurückkehren in den Tab sofort frische Werte holen.
    document.addEventListener('visibilitychange', () => {
        if (!document.hidden) {
            aktualisieren();
        }
    });

    standZeigen();
    planen();
})();
