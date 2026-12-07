// Kelime oyunu: İngilizce kelime, 4 Türkçe şık, her soru için süre sınırı.
// Sorular sunucudan tur tur gelir (GameRound). Her cevap arka planda kaydedilir (GameAnswer);
// bir kelime toplam "retire" kez doğru bilinince sunucu onu oyundan çıkarır.
// Süre dolarsa cevap yanlış sayılır ve doğru şık gösterilir.
(function () {
    'use strict';

    const root = document.getElementById('game');
    if (!root) return;

    const $ = id => document.getElementById(id);
    const roundUrl = root.dataset.roundUrl;
    const answerUrl = root.dataset.answerUrl;
    const seconds = parseInt(root.dataset.seconds, 10) || 20;
    const retire = parseInt(root.dataset.retire, 10) || 3;
    const token = document.querySelector('#gmToken input[name="__RequestVerificationToken"]')?.value;

    const el = {
        start: $('gmStart'), area: $('gmArea'), done: $('gmDone'),
        play: $('gmPlay'), again: $('gmAgain'), next: $('gmNext'),
        index: $('gmIndex'), count: $('gmCount'), score: $('gmScore'),
        bar: $('gmBar'), sec: $('gmSec'),
        source: $('gmSource'), word: $('gmWord'), meta: $('gmMeta'), dots: $('gmDots'),
        options: $('gmOptions'), feedback: $('gmFeedback'), verdict: $('gmVerdict'),
        example: $('gmExample'), ex: $('gmEx'), exTr: $('gmExTr'), exTrRow: $('gmExTrRow'),
        doneTitle: $('gmDoneTitle'), doneText: $('gmDoneText'), missed: $('gmMissed')
    };

    let questions = [];
    let i = -1;
    let q = null;
    let answered = false;
    let score = 0;
    let missed = [];
    let retiredNow = 0;
    let deadline = 0;
    let frame = 0;

    function show(which) {
        el.start.hidden = which !== 'start';
        el.area.hidden = which !== 'area';
        el.done.hidden = which !== 'done';
    }

    async function startRound() {
        if (el.play) el.play.disabled = true;
        el.again.disabled = true;
        try {
            const res = await fetch(roundUrl, { headers: { 'Accept': 'application/json' } });
            if (!res.ok) throw new Error(res.status);
            questions = await res.json();
        } catch (e) {
            questions = [];
        }
        if (el.play) el.play.disabled = false;
        el.again.disabled = false;

        if (questions.length === 0) {
            show('done');
            el.doneTitle.textContent = 'Sorulacak kelime kalmadı';
            el.doneText.textContent = 'Oyundaki bütün kelimeleri bitirdin ya da bağlantı kurulamadı. Sayfayı yenileyip tekrar dene.';
            el.missed.replaceChildren();
            return;
        }

        i = -1; score = 0; missed = []; retiredNow = 0;
        el.score.textContent = '0';
        el.count.textContent = questions.length;
        show('area');
        next();
    }

    function renderDots(correct) {
        el.dots.replaceChildren();
        for (let n = 1; n <= retire; n++) {
            const d = document.createElement('i');
            if (n <= correct) d.className = 'is-on';
            el.dots.appendChild(d);
        }
    }

    function next() {
        i++;
        q = questions[i];
        if (!q) return finish();

        answered = false;
        el.index.textContent = i + 1;
        el.source.textContent = q.source;
        el.word.textContent = q.term;
        el.meta.textContent = [q.partOfSpeech, q.level].filter(Boolean).join(' · ');
        renderDots(q.correct);
        el.feedback.hidden = true;

        el.options.replaceChildren();
        q.options.forEach((text, n) => {
            const li = document.createElement('li');
            const b = document.createElement('button');
            b.type = 'button';
            b.className = 'gm-option';
            b.dataset.n = n;
            const k = document.createElement('kbd');
            k.textContent = n + 1;
            const s = document.createElement('span');
            s.textContent = text;
            b.append(k, s);
            b.addEventListener('click', () => choose(n));
            li.appendChild(b);
            el.options.appendChild(li);
        });

        deadline = performance.now() + seconds * 1000;
        cancelAnimationFrame(frame);
        tick();
        el.options.querySelector('button')?.focus({ preventScroll: true });
    }

    function tick() {
        const left = Math.max(0, deadline - performance.now());
        el.bar.style.width = (left / (seconds * 1000) * 100) + '%';
        el.bar.classList.toggle('is-low', left < 5000);
        el.sec.textContent = Math.ceil(left / 1000);
        if (left <= 0) return choose(-1);
        frame = requestAnimationFrame(tick);
    }

    async function choose(n) {
        if (answered || !q) return;
        answered = true;
        cancelAnimationFrame(frame);

        const ok = n === q.answer;
        const buttons = el.options.querySelectorAll('.gm-option');
        buttons.forEach(b => {
            b.disabled = true;
            const m = parseInt(b.dataset.n, 10);
            if (m === q.answer) b.classList.add('is-right');
            else if (m === n) b.classList.add('is-wrong');
        });

        if (ok) {
            score++;
            el.score.textContent = score;
        } else {
            missed.push(q);
        }

        el.verdict.className = 'gm-verdict ' + (ok ? 'is-ok' : 'is-bad');
        el.verdict.textContent = ok ? 'Doğru!' : (n < 0 ? 'Süre doldu. ' : 'Yanlış. ') + 'Doğrusu: ' + q.options[q.answer];

        if (q.example) {
            el.example.hidden = false;
            el.ex.textContent = q.example;
            el.exTrRow.hidden = !q.exampleTr;
            el.exTr.textContent = q.exampleTr || '';
        } else {
            el.example.hidden = true;
        }
        el.feedback.hidden = false;
        el.next.textContent = '';
        el.next.append(i + 1 < questions.length ? 'Sonraki ' : 'Sonucu gör ', Object.assign(document.createElement('kbd'), { textContent: 'boşluk' }));
        el.next.focus({ preventScroll: true });

        // Sunucuya kaydet (sonucu beklemeden ilerlenebilir)
        const asked = q;
        try {
            const body = new URLSearchParams({ key: asked.key, correct: ok ? 'true' : 'false' });
            if (token) body.append('__RequestVerificationToken', token);
            const res = await fetch(answerUrl, { method: 'POST', body });
            if (res.ok) {
                const r = await res.json();
                if (asked === q) renderDots(r.correct);
                if (r.retired && ok) {
                    retiredNow++;
                    if (asked === q) el.verdict.textContent = 'Doğru! Bu kelimeyi ' + retire + ' kez bildin, artık sorulmayacak.';
                }
            }
        } catch (e) { /* kayıt olmasa da oyun sürsün */ }
    }

    function finish() {
        show('done');
        const total = questions.length;
        el.doneTitle.textContent = score + ' / ' + total + ' doğru';
        const parts = [];
        if (score === total) parts.push('Hepsini bildin, harika!');
        else if (score >= total * 0.7) parts.push('Çok iyi gidiyorsun.');
        else parts.push('Bilemediklerin aşağıda; bir sonraki turlarda yine karşına çıkacaklar.');
        if (retiredNow > 0) parts.push(retiredNow + ' kelimeyi tamamen öğrendin, artık sorulmayacak.');
        el.doneText.textContent = parts.join(' ');

        el.missed.replaceChildren();
        missed.forEach(m => {
            const li = document.createElement('li');
            const b = document.createElement('strong');
            b.lang = 'en';
            b.textContent = m.term;
            const s = document.createElement('span');
            s.textContent = m.options[m.answer];
            li.append(b, s);
            el.missed.appendChild(li);
        });
        el.again.focus({ preventScroll: true });
    }

    el.play?.addEventListener('click', startRound);
    el.again.addEventListener('click', startRound);
    el.next.addEventListener('click', next);

    document.addEventListener('keydown', e => {
        if (e.ctrlKey || e.metaKey || e.altKey) return;
        if (!el.area.hidden && !answered && /^[1-4]$/.test(e.key)) {
            const n = parseInt(e.key, 10) - 1;
            if (q && n < q.options.length) { e.preventDefault(); choose(n); }
            return;
        }
        if (e.key === ' ' || e.key === 'Enter') {
            if (e.target.closest('button, a') && e.key === 'Enter') return;   // odaklı düğme kendi işini yapsın
            if (!el.start.hidden && el.play) { e.preventDefault(); startRound(); }
            else if (!el.area.hidden && answered) { e.preventDefault(); next(); }
        }
    });
})();
