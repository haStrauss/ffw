// Zeichnet den Tagesverlauf der Haustechnik: oben die Betriebsarten der Wärmepumpe, darunter die Leistungen, alle auf
// derselben Zeitachse. Zeigen, Tippen oder die Pfeiltasten wählen einen Zeitpunkt, dessen Werte über den Diagrammen stehen.
// Der laufende Tag aktualisiert sich alle 30 Sekunden.
(() => {
    // Ein neues Datum gleich anzeigen. Beim Eintippen auf der Tastatur ist es zwischendurch unvollständig oder ungültig.
    const tagwahl = document.getElementById('ht-tagwahl');
    tagwahl.elements.tag.addEventListener('change', () => {
        if (tagwahl.checkValidity()) {
            tagwahl.submit();
        }
    });

    // ---- Laufenden Tag aktualisieren ----
    const INTERVALL = 30_000;
    const stand = document.getElementById('ht-stand'); // nur am laufenden Tag
    let zeitgeber;
    let laeuft = false;

    function standZeigen() {
        stand.classList.remove('ht-fehler');
        stand.textContent = `Stand ${new Date().toLocaleTimeString('de-DE')}, aktualisiert sich alle 30 Sekunden`;
    }

    async function aktualisieren() {
        // Im Hintergrund nicht abfragen, beim Zurückkehren geht es sofort weiter.
        if (laeuft || document.hidden) {
            return;
        }

        laeuft = true;
        clearTimeout(zeitgeber);
        try {
            const antwort = await fetch(location.href, { cache: 'no-store', signal: AbortSignal.timeout(20_000) });
            if (!antwort.ok) {
                throw new Error(`HTTP ${antwort.status}`);
            }

            const neu = new DOMParser().parseFromString(await antwort.text(), 'text/html');
            const neuerBereich = neu.getElementById('ht-verlauf');
            // Anmeldung abgelaufen, neuer Tag oder die ersten Werte des Tages: die ganze Seite neu laden.
            if (antwort.redirected || !neu.getElementById('ht-stand') || !neuerBereich !== !bereich
                || neu.querySelector('#ht-tagwahl [name="tag"]').getAttribute('value') !== tagwahl.elements.tag.getAttribute('value')) {
                location.reload();
                return;
            }

            if (bereich) {
                document.getElementById('ht-tagessummen').replaceChildren(...neu.getElementById('ht-tagessummen').childNodes);
                daten = JSON.parse(neuerBereich.dataset.verlauf);
                zeichnen();
            }
            standZeigen();
        } catch {
            stand.classList.add('ht-fehler');
            stand.textContent = 'Aktualisierung fehlgeschlagen, die angezeigten Werte sind veraltet. Neuer Versuch in 30 Sekunden.';
        } finally {
            laeuft = false;
            zeitgeber = setTimeout(aktualisieren, INTERVALL);
        }
    }

    if (stand) {
        standZeigen();
        zeitgeber = setTimeout(aktualisieren, INTERVALL);
        document.addEventListener('visibilitychange', aktualisieren);
    }

    // ---- Diagramme ----
    const bereich = document.getElementById('ht-verlauf');
    if (!bereich) {
        return;
    }

    let daten = JSON.parse(bereich.dataset.verlauf);
    const BETRIEB = [
        { art: 1, name: 'Wärmespeicher', farbe: '#c61b21' },
        { art: 4, name: 'Warmwasser', farbe: '#2b7fc4' },
        { art: 8, name: 'Abtauen', farbe: '#00a37f' },
        { art: 2, name: 'Kühlen', farbe: '#6a4ce2' }
    ];
    // Gekühlt wird selten, die Zeile gibt es nur bei Bedarf.
    const zeilen = () => BETRIEB.filter(b => b.art !== 2 || daten.betrieb.some(([, , art]) => art === 2));

    const positiv = werte => werte.map(w => w === null ? null : Math.max(0, w));
    const negativ = werte => werte.map(w => w === null ? null : Math.min(0, w));
    const diagramme = () => [
        { titel: 'PV-Erzeugung', reihen: [{ werte: daten.pv, farbe: '#e5a800' }] },
        {
            titel: 'Netz', reihen: [
                { name: 'Bezug (oben)', werte: positiv(daten.netz), farbe: '#c61b21' },
                { name: 'Einspeisung (unten)', werte: negativ(daten.netz), farbe: '#1b7a3d' }]
        },
        {
            titel: 'Batterie', reihen: [
                { name: 'Entnahme (oben)', werte: positiv(daten.batterie), farbe: '#6a4ce2' },
                { name: 'Laden (unten)', werte: negativ(daten.batterie), farbe: '#2f9e55' }]
        },
        {
            titel: 'Verbrauch', reihen: [
                { name: 'gesamt', werte: daten.verbrauch, farbe: '#d9661f' },
                { name: 'davon Wärmepumpe', werte: daten.waermepumpe, farbe: '#2b7fc4' }]
        }
    ];

    const RAND = { links: 44, rechts: 12 };
    const HOEHE = 120;
    const zeitformat = new Intl.DateTimeFormat('de-DE', { hour: '2-digit', minute: '2-digit', timeZone: 'Europe/Berlin' });
    const uhrzeit = minute => zeitformat.format(daten.beginn + minute * 60_000);
    const zahl = (wert, stellen) => wert.toLocaleString('de-DE', { minimumFractionDigits: stellen, maximumFractionDigits: stellen });
    const kw = wert => wert === null || wert === undefined ? '–' : `${zahl(Math.abs(wert), 2)} kW`;

    let breite = 0;
    let minute = null; // gewählter Zeitpunkt
    let marken = [];

    const x = m => RAND.links + m / daten.laenge * (breite - RAND.links - RAND.rechts);

    function element(name, klasse, text = '') {
        const neu = document.createElement(name);
        neu.className = klasse;
        neu.textContent = text;
        return neu;
    }

    function svg(name, attribute, inhalt = '') {
        const neu = document.createElementNS('http://www.w3.org/2000/svg', name);
        Object.entries(attribute).forEach(([schluessel, wert]) => neu.setAttribute(schluessel, wert));
        neu.textContent = inhalt;
        return neu;
    }

    // ---- Aufbau: Anzeige der Werte, dann ein Block je Diagramm ----
    const anzeige = element('div', 'ht-ablesen');
    anzeige.setAttribute('role', 'status');
    const flaeche = element('div', 'ht-zeitachse');
    flaeche.tabIndex = 0;
    flaeche.setAttribute('role', 'group');
    flaeche.setAttribute('aria-label', 'Zeitverlauf von 0 bis 24 Uhr. Mit den Pfeiltasten einen Zeitpunkt wählen.');
    bereich.append(anzeige, flaeche);

    function block(titel, reihen, hoehe) {
        const kopf = element('div', 'ht-diagramm-kopf');
        kopf.append(element('h3', '', titel));
        for (const reihe of reihen.filter(r => r.name)) {
            const eintrag = element('span', 'ht-diagramm-legende', reihe.name);
            eintrag.style.setProperty('--farbe', reihe.farbe);
            kopf.append(eintrag);
        }
        const bild = svg('svg', { width: breite, height: hoehe, 'aria-hidden': 'true' });
        flaeche.append(kopf, bild);
        return bild;
    }

    // Senkrechte Linien alle 3 Stunden, auf schmalen Bildschirmen alle 6. Bei der Zeitumstellung hat der Tag 23 oder 25 Stunden.
    function stunden(bild, oben, unten) {
        const abstand = breite < 520 ? 6 : 3;
        for (let m = 0; m <= daten.laenge; m += 60) {
            const stunde = m === daten.laenge ? 24 : Number(uhrzeit(m).slice(0, 2));
            if (stunde % abstand === 0) {
                bild.append(svg('line', { class: 'ht-gitter', x1: x(m), x2: x(m), y1: oben, y2: unten }));
                bild.append(svg('text', { class: 'ht-achse', x: x(m), y: unten + 15, 'text-anchor': 'middle' }, stunde));
            }
        }
    }

    function marke(bild, oben, unten) {
        const linie = svg('line', { class: 'ht-marke', y1: oben, y2: unten });
        bild.append(linie);
        marken.push(linie);
    }

    function betriebZeichnen() {
        const zeile = 26;
        const unten = zeilen().length * (zeile + 16);
        const bild = block('Wärmepumpe', [], unten + 22);
        stunden(bild, 0, unten);
        zeilen().forEach(({ art, name, farbe }, i) => {
            const y = i * (zeile + 16);
            bild.append(svg('text', { class: 'ht-zeile', x: RAND.links, y: y + 12 }, name));
            for (const [von, bis, betriebsart] of daten.betrieb) {
                // Grau: aufgezeichnet, aber nicht in dieser Betriebsart. Ohne Aufzeichnung bleibt die Zeile leer.
                const an = betriebsart === art;
                bild.append(svg('rect', {
                    x: x(von), y: y + 18, height: an ? 14 : 4, width: Math.max(an ? 2 : 0, x(bis) - x(von)),
                    transform: an ? '' : 'translate(0 5)', fill: an ? farbe : '#dee2e6'
                }));
            }
        });
        marke(bild, 0, unten);
    }

    // Glatte Achsenschritte (0,5 / 1 / 2 / 5 ... kW), sodass höchstens etwa vier Linien entstehen.
    function skala(reihen) {
        const alle = reihen.flatMap(r => r.werte).filter(w => w !== null);
        const max = Math.max(0, ...alle);
        const min = Math.min(0, ...alle);
        const spanne = Math.max(max - min, 0.4);
        const schritt = [0.1, 0.2, 0.5, 1, 2, 5, 10, 20, 50].find(s => spanne / s <= 4) ?? 100;
        const oben = Math.max(Math.ceil(max / schritt - 1e-9), min < 0 ? 0 : 1);
        const unten = Math.floor(min / schritt + 1e-9);
        return { schritt, oben, unten };
    }

    // Zusammenhängende Stücke ohne Lücken in der Aufzeichnung
    function stuecke(werte) {
        const ergebnis = [];
        werte.forEach((wert, i) => {
            if (wert === null) {
                return;
            }
            if (i === 0 || werte[i - 1] === null) {
                ergebnis.push([]);
            }
            ergebnis.at(-1).push([x((i + 0.5) * daten.schritt), wert]);
        });
        return ergebnis;
    }

    function leistungZeichnen({ titel, reihen }) {
        const oben = 8;
        const unten = oben + HOEHE;
        const bild = block(`${titel} in kW`, reihen, unten + 22);
        const s = skala(reihen);
        const y = wert => oben + (s.oben - wert / s.schritt) / (s.oben - s.unten) * HOEHE;
        stunden(bild, oben, unten);
        for (let i = s.unten; i <= s.oben; i++) {
            const wert = i * s.schritt;
            bild.append(svg('line', { class: 'ht-gitter', x1: RAND.links, x2: breite - RAND.rechts, y1: y(wert), y2: y(wert) }));
            bild.append(svg('text', { class: 'ht-achse', x: RAND.links - 6, y: y(wert) + 4, 'text-anchor': 'end' }, zahl(Math.abs(wert), s.schritt < 1 ? 1 : 0)));
        }
        for (const { werte, farbe } of reihen) {
            for (const stueck of stuecke(werte)) {
                const linie = stueck.map(([px, wert]) => `${px.toFixed(1)} ${y(wert).toFixed(1)}`).join('L');
                bild.append(svg('path', { d: `M${stueck[0][0].toFixed(1)} ${y(0)}L${linie}L${stueck.at(-1)[0].toFixed(1)} ${y(0)}Z`, fill: farbe, opacity: 0.18 }));
                bild.append(svg('path', { d: `M${linie}`, fill: 'none', stroke: farbe, 'stroke-width': 1.75, 'stroke-linejoin': 'round', 'stroke-linecap': 'round' }));
            }
        }
        // Zuletzt, damit die Nulllinie die Kurven überdeckt, die gerade null sind.
        bild.append(svg('line', { class: 'ht-null', x1: RAND.links, x2: breite - RAND.rechts, y1: y(0), y2: y(0) }));
        marke(bild, oben, unten);
    }

    // ---- Werte zum gewählten Zeitpunkt ----
    function ablesen() {
        marken.forEach(linie => {
            linie.toggleAttribute('hidden', minute === null);
            linie.setAttribute('x1', x(minute ?? 0));
            linie.setAttribute('x2', x(minute ?? 0));
        });

        // Ohne gewählten Zeitpunkt stehen Striche da, damit die Diagramme beim ersten Tippen nicht verrutschen.
        const i = minute === null ? -1 : Math.min(Math.floor(minute / daten.schritt), daten.pv.length - 1);
        const beginn = i * daten.schritt;
        // Gleicher Zeitraum wie die Mittelwerte: Auch ein kurzes Abtauen darin wird genannt.
        const arten = new Set(daten.betrieb.filter(([von, bis]) => von < beginn + daten.schritt && bis > beginn).map(([, , art]) => art));
        const namen = BETRIEB.filter(b => arten.has(b.art)).map(b => b.name);
        const netz = daten.netz[i];
        const batterie = daten.batterie[i];
        const werte = [
            ['Betriebsart', namen.join(', ') || (arten.size ? 'aus' : '–')],
            ['PV', kw(daten.pv[i])],
            [netz < 0 ? 'Einspeisung' : 'Netzbezug', kw(netz)],
            [batterie < 0 ? 'Batterie lädt' : 'aus der Batterie', kw(batterie)],
            ['Verbrauch', kw(daten.verbrauch[i])],
            ['Wärmepumpe', kw(daten.waermepumpe[i])]
        ];
        anzeige.replaceChildren(
            minute === null
                ? element('span', 'ht-ablesen-zeit ht-name', 'Tippe auf ein Diagramm, um die Werte zu sehen.')
                : element('strong', 'ht-ablesen-zeit', `${uhrzeit(beginn)} Uhr`),
            ...werte.map(([name, wert]) => {
                const eintrag = element('span', '');
                eintrag.append(element('span', 'ht-name', name), element('strong', '', wert));
                return eintrag;
            }));
    }

    function waehlen(ereignis) {
        const links = flaeche.getBoundingClientRect().left;
        const anteil = (ereignis.clientX - links - RAND.links) / (breite - RAND.links - RAND.rechts);
        minute = Math.min(Math.max(anteil, 0), 1) * daten.laenge;
        ablesen();
    }

    flaeche.addEventListener('pointermove', waehlen);
    flaeche.addEventListener('pointerdown', waehlen);
    flaeche.addEventListener('pointerleave', ereignis => {
        // Nach dem Tippen auf dem Handy soll der Zeitpunkt stehen bleiben.
        if (ereignis.pointerType === 'mouse') {
            minute = null;
            ablesen();
        }
    });
    flaeche.addEventListener('keydown', ereignis => {
        const schritt = { ArrowLeft: -daten.schritt, ArrowRight: daten.schritt, PageUp: -60, PageDown: 60 }[ereignis.key];
        if (schritt) {
            ereignis.preventDefault();
            minute = Math.min(Math.max((minute ?? daten.laenge / 2) + schritt, 0), daten.laenge - 1);
            ablesen();
        }
    });

    function zeichnen() {
        marken = [];
        flaeche.replaceChildren();
        betriebZeichnen();
        diagramme().forEach(leistungZeichnen);
        ablesen();
    }

    new ResizeObserver(() => {
        const neu = Math.floor(flaeche.clientWidth);
        if (neu > 0 && neu !== breite) {
            breite = neu;
            zeichnen();
        }
    }).observe(flaeche);
})();
