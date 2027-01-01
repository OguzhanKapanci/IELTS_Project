// Writing sınav ekranı: görev geçişi, canlı kelime sayacı, otomatik kayıt, sayaç ve gönderme
// Kaydetme ve kaldığı yerden devam exam-sync.js ile yapılır (tarayıcı + sunucu).
(function () {
    'use strict';

    const form = document.getElementById('writingForm');
    if (!form) return;

    const editors = Array.from(form.querySelectorAll('.w-editor'));
    const sections = Array.from(form.querySelectorAll('.exam-part'));
    const navParts = Array.from(form.querySelectorAll('.nav-part'));
    let submitting = false;
    let saveTimer = 0;

    // Son yazılanlar kaydı beklerken sayfa kapanırsa önce kaydedilir.
    // ExamSync'ten önce eklenir: onun kapanıştaki gönderimi bu kaydı da içersin.
    window.addEventListener('pagehide', () => {
        if (saveTimer) save();
    });

    const sync = window.ExamSync(form, {
        storageKey: 'writing-' + form.dataset.attempt,
        getDraft: () => {
            const texts = {};
            for (const e of editors) texts[e.dataset.task] = e.value;
            return { texts };
        }
    });

    // Sunucudaki kelime sayma kuralıyla aynı: boşlukla ayrılmış, en az bir harf/rakam içeren parçalar
    function countWords(text) {
        return text.split(/\s+/).filter(w => /[\p{L}\p{N}]/u.test(w)).length;
    }

    // ---------- Görev geçişi ----------
    function showTask(order) {
        for (const s of sections) s.hidden = s.dataset.task !== String(order);
        for (const n of navParts) n.classList.toggle('is-active', n.dataset.task === String(order));
        const editor = editors.find(e => e.dataset.task === String(order));
        if (editor) editor.focus({ preventScroll: true });
    }

    for (const b of form.querySelectorAll('.nav-part-btn')) {
        b.addEventListener('click', () => showTask(b.dataset.task));
    }

    // ---------- Kelime sayacı ----------
    function refresh(editor) {
        const n = countWords(editor.value);
        const min = Number(editor.dataset.min);
        const label = n + ' kelime';
        const countEl = form.querySelector('[data-count-for="' + editor.dataset.task + '"]');
        countEl.textContent = label;
        countEl.classList.toggle('is-enough', n >= min);
        const navCount = form.querySelector('[data-nav-count="' + editor.dataset.task + '"]');
        navCount.textContent = label;
        navCount.classList.toggle('is-enough', n >= min);
        return n;
    }

    // ---------- Otomatik kayıt ----------
    function save() {
        clearTimeout(saveTimer);
        saveTimer = 0;
        sync.save();
    }

    function restore() {
        const draft = sync.load() || {};
        // Eski kayıt biçimi: doğrudan { "1": "metin", "2": "metin" }
        const data = draft.texts || (draft.savedAt === undefined ? draft : {});
        for (const e of editors) {
            if (typeof data[e.dataset.task] === 'string') e.value = data[e.dataset.task];
        }
    }

    for (const e of editors) {
        e.addEventListener('input', () => {
            refresh(e);
            clearTimeout(saveTimer);
            saveTimer = setTimeout(save, 400);
        });
    }

    // ---------- Gönderme ----------
    const dialog = document.getElementById('submitDialog');

    document.getElementById('openSubmit').addEventListener('click', () => {
        const parts = editors.map(e => {
            const n = countWords(e.value);
            const min = Number(e.dataset.min);
            return 'Task ' + e.dataset.task + ': ' + n + ' kelime' + (n < min ? ' (en az ' + min + ' olmalı)' : '');
        });
        document.getElementById('submitSummary').textContent = parts.join(' · ');
        dialog.showModal();
    });

    document.getElementById('cancelSubmit').addEventListener('click', () => dialog.close());

    function clearAndMark() {
        submitting = true;
        save(); // gönderim başarısız olursa yazı kaybolmasın; sonuç sayfası açılınca silinir
    }

    form.addEventListener('submit', e => {
        if (!sync.beforeSubmit(e)) {
            dialog.close();
            return;
        }
        clearAndMark();
    });

    window.addEventListener('beforeunload', e => {
        if (!submitting) e.preventDefault();
    });

    // ---------- Sayaç ----------
    const timerEl = document.getElementById('timer');
    const timerText = document.getElementById('timerText');
    const endsAt = Date.now() + Number(timerEl.dataset.seconds) * 1000;
    let timerId = 0;

    function tick() {
        const left = Math.max(0, Math.round((endsAt - Date.now()) / 1000));
        const m = Math.floor(left / 60), s = left % 60;
        timerText.textContent = String(m).padStart(2, '0') + ':' + String(s).padStart(2, '0');
        timerEl.classList.toggle('is-low', left <= 300);
        if (left === 0) {
            clearInterval(timerId);
            clearAndMark();
            sync.submitWhenOnline(); // süre doldu: onay sormadan gönder; bağlantı yoksa gelince gönderir
        }
    }

    timerId = setInterval(tick, 1000);

    // ---------- Başlangıç ----------
    restore();
    editors.forEach(refresh);
    showTask(editors[0].dataset.task);
    tick();
})();
