// Popup für die Warmwasser-Zeitpläne: ein Rad mit 24 Stunden je Wochentag. Außen stehen die eigenen Stunden, innen hat jeder
// andere Zeitplan einen Ring in seiner Farbe. Tippen schaltet eine eigene Stunde um, Ziehen mehrere. Mit der Tastatur:
// Pfeiltasten und Leertaste.
(() => {
    const STUNDEN = 24;
    const popup = document.getElementById('ht-zeitplan');
    const formular = popup.querySelector('form');
    const rad = popup.querySelector('.ht-rad');
    const legende = popup.querySelector('.ht-legende');
    const tage = [...popup.querySelectorAll('[data-tag]')];
    let eigenes;
    let andere = [];
    let felder = [];
    let ringe = [];
    let zeiger, titel, text;
    let tag = 0;
    let jetzt = 0;
    let malen = null; // Beim Ziehen: Wert, den die überstrichenen Stunden bekommen.

    const amTag = profil => profil.plan.slice(tag * STUNDEN, (tag + 1) * STUNDEN);
    const uhrzeit = stunde => `${stunde}–${stunde + 1} Uhr`;

    // ---- Zeichnen ----
    function svg(name, attribute, inhalt = '') {
        const element = document.createElementNS('http://www.w3.org/2000/svg', name);
        Object.entries(attribute).forEach(([schluessel, wert]) => element.setAttribute(schluessel, wert));
        element.textContent = inhalt;
        return element;
    }

    // Ringstück zwischen zwei Uhrzeiten, 0 Uhr oben, im Uhrzeigersinn.
    function stueck(von, bis, innen, aussen) {
        const punkt = (radius, stunde) => {
            const winkel = stunde * Math.PI / 12;
            return `${(radius * Math.sin(winkel)).toFixed(2)} ${(-radius * Math.cos(winkel)).toFixed(2)}`;
        };
        return `M${punkt(innen, von)}L${punkt(aussen, von)}A${aussen} ${aussen} 0 0 1 ${punkt(aussen, bis)}`
            + `L${punkt(innen, bis)}A${innen} ${innen} 0 0 0 ${punkt(innen, von)}Z`;
    }

    function radZeichnen() {
        const stunden = [...Array(STUNDEN).keys()];
        // Ohne andere Zeitpläne wiederholt der innere Ring den eigenen.
        const innen = andere.length ? andere : [eigenes];
        const breite = Math.min(11, 44 / innen.length);
        const beginn = 62 + innen.length * breite + 6;

        felder = stunden.map(stunde => svg('path', {
            class: 'ht-rad-stunde', role: 'checkbox', tabindex: stunde === 0 ? 0 : -1, 'data-stunde': stunde,
            d: stueck(stunde, stunde + 1, beginn, 165)
        }));
        ringe = innen.map((profil, i) => ({
            profil,
            stuecke: stunden.map(stunde => svg('path', {
                class: 'ht-rad-ring', 'data-ring': i, 'data-ring-stunde': stunde,
                d: stueck(stunde + 0.06, stunde + 0.94, 62 + i * breite + 0.8, 62 + (i + 1) * breite - 0.8)
            }))
        }));
        zeiger = svg('path', { class: 'ht-rad-jetzt', d: stueck(jetzt % STUNDEN + 0.06, jetzt % STUNDEN + 0.94, 168, 172) });
        titel = svg('text', { class: 'ht-rad-tag', id: 'ht-rad-tag', y: -8 });
        text = svg('text', { class: 'ht-rad-text', id: 'ht-rad-text', y: 14 });
        const zahlen = stunden.filter(stunde => stunde % 3 === 0).map(stunde => svg('text', {
            class: 'ht-rad-zahl', 'aria-hidden': true,
            x: 187 * Math.sin(stunde * Math.PI / 12), y: -187 * Math.cos(stunde * Math.PI / 12)
        }, stunde));
        rad.replaceChildren(...felder, ...ringe.flatMap(ring => ring.stuecke), zeiger, ...zahlen, titel, text);
    }

    function legendeZeichnen() {
        legende.replaceChildren(...[eigenes, ...andere].map(profil => {
            const zeile = document.createElement('li');
            zeile.style.setProperty('--farbe', profil.farbe);
            const name = document.createElement('strong');
            name.textContent = profil.name || 'Du';
            const temperaturen = profil.ab && profil.bis ? ` ${profil.ab} bis ${profil.bis} °C` : '';
            zeile.append(name, temperaturen);
            return zeile;
        }));
    }

    function anzeigen(stunde, ring) {
        const werte = amTag(eigenes);
        popup.style.setProperty('--farbe', eigenes.farbe);
        felder.forEach((feld, i) => {
            const auch = andere.filter(profil => amTag(profil)[i]).map(profil => profil.name);
            feld.setAttribute('aria-checked', werte[i]);
            feld.setAttribute('aria-label', `${i} bis ${i + 1} Uhr${auch.length ? `, auch ${auch.join(', ')}` : ''}`);
        });
        ringe.forEach(({ profil, stuecke }) => {
            const geplant = amTag(profil);
            stuecke.forEach((element, i) => { element.style.fill = geplant[i] ? profil.farbe : ''; });
        });
        zeiger.style.display = Math.floor(jetzt / STUNDEN) === tag ? '' : 'none';
        tage.forEach((knopf, i) => {
            knopf.setAttribute('aria-pressed', i === tag);
            knopf.classList.toggle('ht-geplant', eigenes.plan.slice(i * STUNDEN, (i + 1) * STUNDEN).includes(true));
        });

        const anzahl = werte.filter(Boolean).length;
        titel.textContent = ring === undefined ? tage[tag].dataset.tag : kurz(ringe[ring].profil.name);
        text.textContent = stunde !== undefined ? uhrzeit(stunde)
            : anzahl === 0 ? 'nichts geplant'
            : anzahl === 1 ? '1 Stunde'
            : `${anzahl} Stunden`;
    }

    // In der Mitte ist nur für etwa zwölf Zeichen Platz, der ganze Name steht in der Legende.
    const kurz = name => (name.length > 12 ? `${name.slice(0, 11)}…` : name);

    function setzen(stunde, wert) {
        eigenes.plan[tag * STUNDEN + stunde] = wert;
        anzeigen(stunde);
    }

    function fokussieren(stunde) {
        felder.forEach((feld, i) => feld.setAttribute('tabindex', i === stunde ? 0 : -1));
        felder[stunde].focus();
    }

    // ---- Öffnen und Formular ----
    document.getElementById('ht-zeitplan-knopf').addEventListener('click', () => {
        const stand = document.getElementById('ht-plan-stand').dataset;
        [eigenes, ...andere] = JSON.parse(stand.zeitplaene)
            .map(profil => ({ ...profil, plan: [...profil.plan].map(zeichen => zeichen === '1') }));
        jetzt = Number(stand.jetzt);
        tag = Math.floor(jetzt / STUNDEN);
        formular.reset();
        formular.dispatchEvent(new Event('input'));
        radZeichnen();
        anzeigen();
        popup.showModal();
    });

    // Name, Farbe und Temperaturen (nur bei angemeldeten Benutzern) sofort im Rad und in der Legende zeigen.
    formular.addEventListener('input', () => {
        const { name, ein, aus } = formular.elements;
        if (name) {
            const farbe = formular.querySelector('[name="farbe"]:checked');
            Object.assign(eigenes, {
                name: name.value.trim(), ab: ein.value, bis: aus.value, farbe: farbe?.dataset.hex ?? eigenes.farbe
            });
        }
        legendeZeichnen();
        if (popup.open) {
            anzeigen();
        }
    });

    formular.addEventListener('submit', ereignis => {
        formular.elements.plan.value = eigenes.plan.map(wert => (wert ? '1' : '0')).join('');
        ereignis.submitter.disabled = true;
    });

    tage.forEach((knopf, i) => knopf.addEventListener('click', () => {
        tag = i;
        anzeigen();
    }));

    document.getElementById('ht-plan-alle').addEventListener('click', () => {
        eigenes.plan = tage.flatMap(() => amTag(eigenes));
        anzeigen();
    });

    // ---- Maus und Finger ----
    const zahl = wert => (wert === undefined ? undefined : Number(wert));

    rad.addEventListener('pointerdown', ereignis => {
        const { stunde, ring, ringStunde } = ereignis.target.dataset;
        if (ring !== undefined) {
            anzeigen(zahl(ringStunde), zahl(ring));
        }
        if (stunde === undefined || ereignis.button !== 0) {
            return;
        }
        ereignis.preventDefault();
        // Alle Bewegungen bis zum Loslassen ans Rad schicken, auch wenn der Zeiger es verlässt.
        rad.setPointerCapture(ereignis.pointerId);
        fokussieren(Number(stunde));
        malen = !amTag(eigenes)[stunde];
        setzen(Number(stunde), malen);
    });

    rad.addEventListener('pointermove', ereignis => {
        const { stunde, ring, ringStunde } = document.elementFromPoint(ereignis.clientX, ereignis.clientY)?.dataset ?? {};
        if (malen === null) {
            anzeigen(zahl(stunde ?? ringStunde), zahl(ring));
        } else if (stunde !== undefined) {
            setzen(Number(stunde), malen);
        }
    });

    for (const ende of ['pointerup', 'pointercancel']) {
        rad.addEventListener(ende, () => { malen = null; });
    }

    // Beim Tippen mit dem Finger soll stehen bleiben, was man angetippt hat.
    rad.addEventListener('pointerleave', ereignis => {
        if (ereignis.pointerType === 'mouse') {
            anzeigen();
        }
    });

    // ---- Tastatur ----
    rad.addEventListener('keydown', ereignis => {
        const stunde = zahl(ereignis.target.dataset.stunde);
        const schritt = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 }[ereignis.key];
        if (stunde === undefined) {
            return;
        }
        if (schritt) {
            ereignis.preventDefault();
            const neu = (stunde + schritt + STUNDEN) % STUNDEN;
            fokussieren(neu);
            anzeigen(neu);
        } else if (ereignis.key === ' ' || ereignis.key === 'Enter') {
            ereignis.preventDefault();
            setzen(stunde, !amTag(eigenes)[stunde]);
        }
    });
})();
