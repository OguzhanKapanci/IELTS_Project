// Ortak sınav ekranı (Reading, Listening): part geçişi, soru gezgini, otomatik kaydetme, gönderme.
// Kaydetme ve kaldığı yerden devam exam-sync.js ile yapılır (tarayıcı + sunucu).
// Sayaç sadece sayfada #timer[data-seconds] varsa çalışır (Reading). Listening'in süresini oynatıcı yönetir.
// Diğer scriptler için window.ExamUI üzerinden showPart / goTo / submitNow sunulur.
(function () {
    'use strict';

    const form = document.getElementById('examForm');
    if (!form) return;

    const attemptId = form.dataset.attempt;
    const total = Number(form.dataset.total);
    let submitting = false;

    // Listening oynatıcısı kendi durumunu (çalan part, saniye) taslağa ekler
    let extraProvider = null;
    let restoredExtra = null;

    // Vurgular ve notlar (exam-marks.js) da aynı taslakta saklanır
    let marksProvider = null;
    let restoredMarks = [];

    const sync = window.ExamSync(form, {
        storageKey: 'attempt-' + attemptId,
        getDraft: () => ({
            answers: collect(),
            extra: extraProvider ? extraProvider() : undefined,
            marks: marksProvider ? marksProvider() : undefined
        })
    });

    const parts = Array.from(document.querySelectorAll('.exam-part'));
    const navParts = Array.from(document.querySelectorAll('.nav-part'));
    const navButtons = Array.from(document.querySelectorAll('.nav-q'));
    const numbers = navButtons.map(b => Number(b.dataset.q));
    let currentNumber = numbers[0];

    // ---------- Tarayıcı önerileri ----------
    // Tarayıcı daha önce yazılan cevapları kutunun adına göre hatırlayıp öneriyor. Yazı kutularının adı
    // her açılışta rastgele olur, eşleşecek geçmiş kalmaz; gerçek adlar gönderim sırasında yerine konur.
    if ('onformdata' in window) {
        const realNames = new Map();
        for (const input of form.querySelectorAll('input.q-input')) {
            const alias = 'f' + Math.random().toString(36).slice(2, 12) + realNames.size;
            realNames.set(alias, input.name);
            input.name = alias;
        }
        form.addEventListener('formdata', e => {
            for (const [alias, name] of realNames) {
                if (!e.formData.has(alias)) continue;
                e.formData.set(name, e.formData.get(alias));
                e.formData.delete(alias);
            }
        });
    }

    // ---------- Cevaplar ----------
    function fieldsFor(number) {
        // Sadece cevap alanları: soru kutusunun (div.q) da data-number'ı var, onu dahil etme
        return form.querySelectorAll('input[data-number="' + number + '"], select[data-number="' + number + '"]');
    }

    function valueOf(number) {
        const fields = fieldsFor(number);
        for (const f of fields) {
            if (f.type === 'radio') {
                if (f.checked) return f.value;
            } else if (f.value.trim() !== '') {
                return f.value.trim();
            }
        }
        return '';
    }

    function collect() {
        const data = {};
        for (const n of numbers) {
            const v = valueOf(n);
            if (v) data[n] = v;
        }
        return data;
    }

    function restore() {
        const draft = sync.load() || {};
        // Eski kayıt biçimi: doğrudan { "1": "cevap", ... }
        const saved = draft.answers || (draft.savedAt === undefined ? draft : {});
        restoredExtra = draft.extra || null;
        restoredMarks = Array.isArray(draft.marks) ? draft.marks : [];
        for (const [n, v] of Object.entries(saved)) {
            for (const f of fieldsFor(n)) {
                if (f.type === 'radio') f.checked = f.value === v;
                else f.value = v;
            }
        }
    }

    function save() {
        sync.save();
    }

    function refreshNav() {
        let answered = 0;
        const perPart = {};
        for (const btn of navButtons) {
            const has = valueOf(btn.dataset.q) !== '';
            btn.classList.toggle('is-answered', has);
            if (has) {
                answered++;
                perPart[btn.dataset.part] = (perPart[btn.dataset.part] || 0) + 1;
            }
        }
        for (const el of document.querySelectorAll('[data-part-count]')) {
            const p = el.dataset.partCount;
            const count = navButtons.filter(b => b.dataset.part === p).length;
            el.textContent = (perPart[p] || 0) + '/' + count;
        }
        return answered;
    }

    // ---------- Birden fazla seçimli sorular (Choose TWO letters) ----------
    // Seçilen harfler alfabetik sırayla soru numaralarının gizli alanlarına yazılır; sınırdan fazlası seçilemez.
    const multis = Array.from(form.querySelectorAll('.q-multi'));

    function syncMulti(block) {
        const hidden = Array.from(block.querySelectorAll('input[type=hidden][data-number]'));
        const boxes = Array.from(block.querySelectorAll('input[type=checkbox]'));
        const picked = boxes.filter(b => b.checked).map(b => b.value).sort();
        hidden.forEach((h, i) => { h.value = picked[i] || ''; });
        for (const b of boxes) b.disabled = !b.checked && picked.length >= hidden.length;
    }

    function restoreMulti(block) {
        const values = Array.from(block.querySelectorAll('input[type=hidden][data-number]')).map(h => h.value).filter(Boolean);
        for (const b of block.querySelectorAll('input[type=checkbox]')) b.checked = values.includes(b.value);
        syncMulti(block);
    }

    for (const block of multis) {
        block.addEventListener('change', e => { if (e.target.type === 'checkbox') syncMulti(block); });
    }

    form.addEventListener('input', () => { save(); refreshNav(); });
    form.addEventListener('change', () => { save(); refreshNav(); });

    // ---------- Part ve soru geçişi ----------
    function showPart(order) {
        for (const p of parts) p.hidden = p.dataset.part !== String(order);
        for (const np of navParts) np.classList.toggle('is-active', np.dataset.part === String(order));
    }

    function goTo(number, focus) {
        const btn = navButtons.find(b => b.dataset.q === String(number));
        if (!btn) return;
        currentNumber = Number(number);
        showPart(btn.dataset.part);

        for (const b of navButtons) b.classList.toggle('is-current', b === btn);
        for (const q of document.querySelectorAll('.q.is-current')) q.classList.remove('is-current');

        let q = document.getElementById('q-' + number);
        if (q && q.classList.contains('q-anchor')) q = q.closest('.q');
        if (q) {
            q.classList.add('is-current');
            q.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
            if (focus) {
                const field = q.querySelector('input:not([type=radio]), select, input[type=radio]:checked, input[type=radio]');
                if (field) field.focus({ preventScroll: true });
            }
        }
    }

    for (const b of navButtons) b.addEventListener('click', () => goTo(b.dataset.q, true));

    for (const b of document.querySelectorAll('.nav-part-btn')) {
        b.addEventListener('click', () => {
            const first = navButtons.find(n => n.dataset.part === b.dataset.part);
            if (first) goTo(first.dataset.q, false);
        });
    }

    document.getElementById('prevQ').addEventListener('click', () => {
        const i = numbers.indexOf(currentNumber);
        if (i > 0) goTo(numbers[i - 1], true);
    });
    document.getElementById('nextQ').addEventListener('click', () => {
        const i = numbers.indexOf(currentNumber);
        if (i < numbers.length - 1) goTo(numbers[i + 1], true);
    });

    // Bir soruya tıklanınca/odaklanınca gezginde de seçili olsun
    form.addEventListener('focusin', e => {
        const q = e.target.closest('.q');
        if (q && Number(q.dataset.number) !== currentNumber) {
            currentNumber = Number(q.dataset.number);
            for (const b of navButtons) b.classList.toggle('is-current', b.dataset.q === q.dataset.number);
            for (const el of document.querySelectorAll('.q.is-current')) el.classList.remove('is-current');
            q.classList.add('is-current');
        }
    });

    // ---------- Gönderme ----------
    const dialog = document.getElementById('submitDialog');

    document.getElementById('openSubmit').addEventListener('click', () => {
        const answered = refreshNav();
        const empty = total - answered;
        document.getElementById('submitSummary').textContent =
            total + ' sorudan ' + answered + ' tanesini cevapladın.' +
            (empty > 0 ? ' ' + empty + ' soru boş.' : '');
        dialog.showModal();
    });

    document.getElementById('cancelSubmit').addEventListener('click', () => dialog.close());

    // Tarayıcıdaki taslak gönderimden sonra sonuç sayfasında silinir (gönderim başarısız olursa kaybolmasın)
    form.addEventListener('submit', e => {
        // Cevap kutusunda Enter'a basmak testi bitirmesin: gönderim yalnızca onay penceresinden yapılır
        if (!dialog.open) {
            e.preventDefault();
            return;
        }
        if (!sync.beforeSubmit(e)) {
            dialog.close();
            return;
        }
        submitting = true;
    });

    window.addEventListener('beforeunload', e => {
        if (!submitting) e.preventDefault();
    });

    function submitNow() {
        submitting = true;
        sync.submitWhenOnline(); // onay sormadan gönder (süre doldu); bağlantı yoksa gelince gönderir
    }

    // ---------- Sayaç (sadece Reading) ----------
    const timerEl = document.getElementById('timer');
    if (timerEl && timerEl.dataset.seconds) {
        const timerText = document.getElementById('timerText');
        const endsAt = Date.now() + Number(timerEl.dataset.seconds) * 1000;
        let timerId = 0;

        const tick = () => {
            const left = Math.max(0, Math.round((endsAt - Date.now()) / 1000));
            timerText.textContent = formatTime(left);
            timerEl.classList.toggle('is-low', left <= 300);
            if (left === 0) {
                clearInterval(timerId);
                submitNow();
            }
        };

        timerId = setInterval(tick, 1000);
        tick();
    }

    function formatTime(totalSeconds) {
        const m = Math.floor(totalSeconds / 60);
        const s = totalSeconds % 60;
        return String(m).padStart(2, '0') + ':' + String(s).padStart(2, '0');
    }

    // ---------- Harita büyütme ----------
    // Harita sorularındaki görsel yeni sekmede değil, aynı sayfada tam ekran açılır (sınav sayfasından çıkılmaz).
    // Açık pencerede görsele tıklamak yakınlaştırır / uzaklaştırır; Esc, kapat düğmesi veya boşluğa tıklamak kapatır.
    const mapButtons = form.querySelectorAll('.q-map-open');
    if (mapButtons.length) {
        const viewer = document.createElement('dialog');
        viewer.className = 'map-viewer';
        viewer.setAttribute('aria-label', 'Harita');
        viewer.innerHTML =
            '<button type="button" class="map-viewer-close" aria-label="Kapat">&times;</button>' +
            '<div class="map-viewer-body"><img alt="" /></div>' +
            '<p class="map-viewer-hint">Yakınlaştırmak için haritaya dokun</p>';
        document.body.appendChild(viewer);

        const body = viewer.querySelector('.map-viewer-body');
        const big = body.querySelector('img');

        const close = () => {
            viewer.classList.remove('is-zoomed');
            viewer.close();
        };

        mapButtons.forEach(btn => btn.addEventListener('click', () => {
            const img = btn.querySelector('img');
            big.src = img.currentSrc || img.src;
            big.alt = img.alt;
            viewer.classList.remove('is-zoomed');
            viewer.showModal();
        }));

        const hint = viewer.querySelector('.map-viewer-hint');
        big.addEventListener('click', e => {
            e.stopPropagation();
            const zoomed = viewer.classList.toggle('is-zoomed');
            hint.textContent = zoomed ? 'Küçültmek için haritaya dokun' : 'Yakınlaştırmak için haritaya dokun';
        });
        viewer.querySelector('.map-viewer-close').addEventListener('click', close);
        // Görselin dışına (karartılmış alana) tıklayınca kapanır
        viewer.addEventListener('click', e => {
            if (e.target === viewer || e.target === body) close();
        });
        viewer.addEventListener('close', () => {
            viewer.classList.remove('is-zoomed');
            hint.textContent = 'Yakınlaştırmak için haritaya dokun';
        });
    }

    // ---------- Başlangıç ----------
    restore();
    multis.forEach(restoreMulti);
    refreshNav();
    goTo(numbers[0], false);

    window.ExamUI = {
        showPart, goTo, submitNow, formatTime, attemptId,
        saveDraft: save,
        setExtraProvider: fn => { extraProvider = fn; },
        restoredExtra,
        setMarksProvider: fn => { marksProvider = fn; },
        restoredMarks
    };
})();
