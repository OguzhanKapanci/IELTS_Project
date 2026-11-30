// Listening oynatıcısı: gerçek sınavdaki gibi kayıt bir kez çalar.
// - Durdurma / geri sarma yok (audio öğelerinin kontrolleri yok, beklenmedik duraklamada devam ettirilir)
// - Hangi Part çalıyorsa o Part'ın soruları ekrana gelir
// - Sayfa yenilenirse kaldığı yerden devam eder (konum tarayıcıda saklanır)
// - Kayıt bitince 2 dakikalık kontrol süresi, sonra otomatik gönderim
(function () {
    'use strict';

    const ui = window.ExamUI;
    if (!ui) return;

    const REVIEW_SECONDS = 120;
    const stateKey = 'listening-pos-' + ui.attemptId;

    const audios = Array.from(document.querySelectorAll('.part-audio'));
    const gate = document.getElementById('audioGate');
    const gateStart = document.getElementById('gateStart');
    const label = document.getElementById('audioLabel');
    const timeEl = document.getElementById('audioTime');
    const statusEl = document.getElementById('audioStatus');
    const bar = document.getElementById('audioBar');
    const volume = document.getElementById('volume');

    // { index: çalan part sırası, time: saniye, reviewEndsAt: kontrol süresinin bittiği an (ms) }
    let state = load() || { index: 0, time: 0, reviewEndsAt: null };
    let current = null;
    let lastSave = 0;
    let reviewTimer = 0;

    function load() {
        try { return JSON.parse(localStorage.getItem(stateKey)); } catch { return null; }
    }

    function save() {
        try { localStorage.setItem(stateKey, JSON.stringify(state)); } catch { /* yoksay */ }
    }

    // ---------- Ses seviyesi ----------
    const savedVolume = Number(localStorage.getItem('listening-volume'));
    if (!Number.isNaN(savedVolume) && localStorage.getItem('listening-volume') !== null) volume.value = String(savedVolume);

    function applyVolume() {
        for (const a of audios) a.volume = Number(volume.value);
        try { localStorage.setItem('listening-volume', volume.value); } catch { /* yoksay */ }
    }
    volume.addEventListener('input', applyVolume);
    applyVolume();

    // ---------- Oynatma ----------
    function partNumber(index) {
        return audios[index].dataset.part;
    }

    function showQuestionsOf(index) {
        const first = document.querySelector('.nav-q[data-part="' + partNumber(index) + '"]');
        if (first) ui.goTo(first.dataset.q, false);
    }

    function playPart(index, fromTime) {
        if (index >= audios.length) {
            startReview();
            return;
        }

        state.index = index;
        current = audios[index];
        showQuestionsOf(index);

        const start = () => {
            if (fromTime > 0 && fromTime < current.duration) current.currentTime = fromTime;
            current.play().catch(() => showGate(true)); // tarayıcı engellerse tekrar tıklat
        };

        if (current.readyState >= 1) start();
        else current.addEventListener('loadedmetadata', start, { once: true });
    }

    for (const [i, a] of audios.entries()) {
        a.addEventListener('ended', () => {
            state.time = 0;
            save();
            playPart(i + 1, 0);
        });

        // Kayıt durdurulamaz: işletim sisteminin medya tuşu vb. ile durursa devam ettir
        a.addEventListener('pause', () => {
            if (a === current && !a.ended && state.reviewEndsAt === null && gate.hidden) {
                a.play().catch(() => showGate(true));
            }
        });

        a.addEventListener('timeupdate', () => {
            if (a !== current) return;
            state.time = a.currentTime;
            const now = Date.now();
            if (now - lastSave > 2000) {
                lastSave = now;
                save();
            }
            render();
        });
    }

    // ---------- Durum göstergesi ----------
    function remainingSeconds() {
        let left = REVIEW_SECONDS;
        for (let i = state.index; i < audios.length; i++) {
            const d = audios[i].duration;
            if (!Number.isFinite(d)) return null; // süreler henüz bilinmiyor
            left += i === state.index ? d - (audios[i].currentTime || state.time) : d;
        }
        return Math.max(0, Math.round(left));
    }

    function totalSeconds() {
        let total = REVIEW_SECONDS;
        for (const a of audios) {
            if (!Number.isFinite(a.duration)) return null;
            total += a.duration;
        }
        return total;
    }

    function render() {
        if (state.reviewEndsAt !== null) return;
        // Kayıt başlamadan sadece toplam süreyi göster
        label.textContent = current ? 'Part ' + partNumber(state.index) + ' çalıyor' : 'Başlamaya hazır';
        const left = remainingSeconds();
        const total = totalSeconds();
        if (left !== null) timeEl.textContent = ui.formatTime(left);
        if (left !== null && total) bar.style.width = (100 - (left / total) * 100).toFixed(1) + '%';
    }

    // ---------- Kontrol süresi ----------
    function startReview() {
        current = null;
        if (state.reviewEndsAt === null) {
            state.reviewEndsAt = Date.now() + REVIEW_SECONDS * 1000;
            save();
        }
        statusEl.classList.add('is-review');
        label.textContent = 'Kontrol süresi';
        bar.style.width = '100%';

        const tick = () => {
            const left = Math.max(0, Math.round((state.reviewEndsAt - Date.now()) / 1000));
            timeEl.textContent = ui.formatTime(left);
            statusEl.classList.toggle('is-low', left <= 30);
            if (left === 0) {
                clearInterval(reviewTimer);
                localStorage.removeItem(stateKey);
                ui.submitNow();
            }
        };
        clearInterval(reviewTimer);
        reviewTimer = setInterval(tick, 1000);
        tick();
    }

    // ---------- Başlangıç ekranı ----------
    function showGate(resume) {
        gate.hidden = false;
        document.getElementById('gateResume').hidden = !resume;
        document.getElementById('gateTitle').textContent = resume ? 'Kaldığın yerden devam et' : 'Başlamadan önce';
        gateStart.textContent = resume ? 'Devam et' : 'Kaydı başlat';
    }

    gateStart.addEventListener('click', () => {
        gate.hidden = true;
        if (state.reviewEndsAt !== null) startReview();
        else playPart(state.index, state.time);
    });

    // Gönderilince konumu sil
    document.getElementById('examForm').addEventListener('submit', () => localStorage.removeItem(stateKey));

    // Süreler yüklenince göstergeyi güncelle
    for (const a of audios) a.addEventListener('loadedmetadata', render);

    const resuming = state.time > 0 || state.index > 0 || state.reviewEndsAt !== null;
    showGate(resuming);
    if (resuming) showQuestionsOf(Math.min(state.index, audios.length - 1));
})();
