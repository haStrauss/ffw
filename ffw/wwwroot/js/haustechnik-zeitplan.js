// Popup für den Warmwasser-Zeitplan: ein Rad mit 24 Stunden je Wochentag.
// Tippen schaltet eine Stunde um, Ziehen mehrere. Mit der Tastatur: Pfeiltasten und Leertaste.
(() => {
    const STUNDEN = 24;
    const popup = document.getElementById('ht-zeitplan');
    const rad = popup.querySelector('.ht-rad');
    const felder = [...rad.querySelectorAll('[data-stunde]')];
    const tage = [...popup.querySelectorAll('[data-tag]')];
    const titel = document.getElementById('ht-rad-tag');
    const text = document.getElementById('ht-rad-text');
    const nurAnsehen = popup.dataset.nurAnsehen === 'true';
    let plan = [];
    let tag = 0;
    let jetzt = 0;
    let malen = null; // Beim Ziehen: Wert, den die überstrichenen Stunden bekommen.

    if (nurAnsehen) {
        felder.forEach(feld => feld.setAttribute('aria-disabled', 'true'));
    }

    const heute = () => plan.slice(tag * STUNDEN, (tag + 1) * STUNDEN);

    function anzeigen(stunde) {
        const werte = heute();
        felder.forEach((feld, i) => {
            feld.setAttribute('aria-checked', werte[i]);
            feld.classList.toggle('ht-jetzt', tag * STUNDEN + i === jetzt);
        });
        tage.forEach((knopf, i) => {
            knopf.setAttribute('aria-pressed', i === tag);
            knopf.classList.toggle('ht-geplant', plan.slice(i * STUNDEN, (i + 1) * STUNDEN).includes(true));
        });
        titel.textContent = tage[tag].dataset.tag;
        const anzahl = werte.filter(Boolean).length;
        text.textContent = stunde !== undefined ? `${stunde}–${stunde + 1} Uhr`
            : anzahl === 0 ? 'nichts geplant'
            : anzahl === 1 ? '1 Stunde'
            : `${anzahl} Stunden`;
    }

    function setzen(stunde, wert) {
        plan[tag * STUNDEN + stunde] = wert;
        anzeigen(stunde);
    }

    function fokussieren(stunde) {
        felder.forEach((feld, i) => { feld.tabIndex = i === stunde ? 0 : -1; });
        felder[stunde].focus();
    }

    const stundeVon = element => {
        const feld = element?.closest?.('.ht-rad [data-stunde]');
        return feld ? Number(feld.dataset.stunde) : undefined;
    };

    document.getElementById('ht-zeitplan-knopf').addEventListener('click', () => {
        const stand = document.getElementById('ht-plan-stand').dataset;
        plan = [...stand.plan].map(zeichen => zeichen === '1');
        jetzt = Number(stand.jetzt);
        tag = Math.floor(jetzt / STUNDEN);
        anzeigen();
        popup.showModal();
    });

    tage.forEach((knopf, i) => knopf.addEventListener('click', () => {
        tag = i;
        anzeigen();
    }));

    document.getElementById('ht-plan-alle')?.addEventListener('click', () => {
        plan = tage.flatMap(heute);
        anzeigen();
    });

    // ---- Maus und Finger ----
    rad.addEventListener('pointerdown', ereignis => {
        const stunde = stundeVon(ereignis.target);
        if (nurAnsehen || stunde === undefined || ereignis.button !== 0) {
            return;
        }
        ereignis.preventDefault();
        // Alle Bewegungen bis zum Loslassen ans Rad schicken, auch wenn der Zeiger es verlässt.
        rad.setPointerCapture(ereignis.pointerId);
        fokussieren(stunde);
        malen = !heute()[stunde];
        setzen(stunde, malen);
    });

    rad.addEventListener('pointermove', ereignis => {
        const stunde = stundeVon(document.elementFromPoint(ereignis.clientX, ereignis.clientY));
        if (malen === null) {
            anzeigen(stunde);
        } else if (stunde !== undefined) {
            setzen(stunde, malen);
        }
    });

    for (const ende of ['pointerup', 'pointercancel']) {
        rad.addEventListener(ende, () => { malen = null; });
    }
    rad.addEventListener('pointerleave', () => anzeigen());

    // ---- Tastatur ----
    rad.addEventListener('keydown', ereignis => {
        const stunde = stundeVon(ereignis.target);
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
            if (!nurAnsehen) {
                setzen(stunde, !heute()[stunde]);
            }
        }
    });

    popup.querySelector('form').addEventListener('submit', ereignis => {
        ereignis.target.elements.plan.value = plan.map(wert => (wert ? '1' : '0')).join('');
        ereignis.submitter.disabled = true;
    });
})();
