// Pasaparola: harf çemberi, 3 dakikalık tek süre, pas geçilen harflere son harften sonra dönülür.
// Cevaplar burada denetlenir (ses gecikmesin); oyun bitince yalnızca sonuç sunucuya kaydedilir.
(function () {
    'use strict';

    const root = document.getElementById('pasaparola');
    if (!root) return;

    const $ = id => document.getElementById(id);
    const questions = JSON.parse($('ppData').textContent);
    const total = parseInt(root.dataset.seconds, 10) * 1000;
    const token = document.querySelector('#ppToken input[name="__RequestVerificationToken"]')?.value;
    const input = $('ppInput');

    const STATES = { todo: 'bekliyor', ok: 'doğru', bad: 'yanlış', pass: 'pas' };
    let state = [];      // her harf: todo | ok | bad | pass
    let given = [];      // yazılan yanlış cevaplar
    let cur = -1;
    let deadline = 0;
    let timer = 0;
    let lastTick = 0;
    let running = false;

    // ---------------- Sesler (dosya yok, tarayıcı üretir) ----------------
    let audio = null;
    let soundOn = true;
    try { soundOn = localStorage.getItem('pasaparola-sound') !== 'off'; } catch { /* depolama kapalı */ }

    function tone(freq, start, length, volume, type) {
        const t = audio.currentTime + start;
        const osc = audio.createOscillator();
        const gain = audio.createGain();
        osc.type = type || 'sine';
        osc.frequency.value = freq;
        gain.gain.setValueAtTime(0.0001, t);
        gain.gain.exponentialRampToValueAtTime(volume, t + 0.01);
        gain.gain.exponentialRampToValueAtTime(0.0001, t + length);
        osc.connect(gain).connect(audio.destination);
        osc.start(t);
        osc.stop(t + length + 0.05);
    }

    const sounds = {
        ok() { tone(1318.5, 0, 0.9, 0.3); tone(2637, 0, 0.5, 0.1); tone(3951, 0, 0.25, 0.04); },   // dıng
        bad() { tone(155, 0, 0.35, 0.16, 'square'); tone(116, 0.12, 0.4, 0.16, 'square'); },
        pass() { tone(520, 0, 0.12, 0.12, 'triangle'); tone(390, 0.09, 0.16, 0.12, 'triangle'); },
        tick() { tone(900, 0, 0.05, 0.08, 'square'); },
        end() { tone(784, 0, 0.3, 0.2); tone(659, 0.2, 0.3, 0.2); tone(523, 0.4, 0.7, 0.2); }
    };

    function play(name) {
        if (!soundOn || !audio) return;
        try { sounds[name](); } catch { /* ses çalınamazsa oyun sürsün */ }
    }

    // Tarayıcılar sesi ancak kullanıcı bir yere bastıktan sonra açar
    function openAudio() {
        const Ctx = window.AudioContext || window.webkitAudioContext;
        if (!Ctx) return;
        audio = audio || new Ctx();
        if (audio.state === 'suspended') audio.resume();
    }

    function showSound() {
        $('ppSound').textContent = soundOn ? 'Ses açık' : 'Ses kapalı';
        $('ppSound').setAttribute('aria-pressed', String(soundOn));
    }

    // ---------------- Cevap karşılaştırma ----------------
    // Büyük harf ve Türkçe klavyenin ı/İ harfleri sorun olmaz; İngiliz ve Amerikan yazımları aynı sayılır.
    function plain(text) {
        return text.trim().replace(/[ıİI]/g, 'i').toLowerCase().normalize('NFD').replace(/[^a-z]/g, '');
    }
    function spelling(text) {
        return plain(text).replace(/our/g, 'or').replace(/is(e|ed|er|ing|ation)$/, 'iz$1').replace(/yse$/, 'yze');
    }
    function isRight(q, text) {
        const t = spelling(text);
        return [q.answer, ...q.also].some(a => spelling(a) === t);
    }

    // ---------------- Çember ----------------
    const letters = questions.map((q, i) => {
        const li = document.createElement('li');
        const angle = (i / questions.length) * 2 * Math.PI;
        li.style.left = (50 + 45 * Math.sin(angle)) + '%';
        li.style.top = (50 - 45 * Math.cos(angle)) + '%';
        li.textContent = q.letter;
        $('ppLetters').appendChild(li);
        return li;
    });

    function paint() {
        letters.forEach((li, i) => {
            li.className = 'is-' + state[i] + (running && i === cur ? ' is-current' : '');
            li.setAttribute('aria-label', questions[i].letter + ', ' + (running && i === cur ? 'sıradaki' : STATES[state[i]]));
        });
        $('ppOk').textContent = count('ok');
        $('ppBad').textContent = count('bad');
        $('ppLeft').textContent = count('todo') + count('pass');
    }

    const count = s => state.filter(x => x === s).length;

    // ---------------- Oyun ----------------
    function start() {
        openAudio();
        state = questions.map(() => 'todo');
        given = questions.map(() => '');
        cur = -1;
        running = true;
        $('ppIntro').hidden = true;
        $('ppOver').hidden = true;
        $('ppRules').hidden = true;
        $('ppResult').hidden = true;
        $('ppPlay').hidden = false;
        $('ppScore').hidden = false;
        say('');
        deadline = performance.now() + total;
        lastTick = 0;
        clearInterval(timer);
        timer = setInterval(clock, 200);
        clock();
        next();
        // Dar ekranda doğru/yanlış yazısı çemberin üstündedir, o da görünsün
        const above = $('ppFeedback').offsetTop < $('ppRing').offsetTop;
        $(above ? 'ppFeedback' : 'ppRing').scrollIntoView({ block: 'start' });
    }

    function clock() {
        const left = Math.max(0, deadline - performance.now());
        const sec = Math.ceil(left / 1000);
        $('ppTime').textContent = Math.floor(sec / 60) + ':' + String(sec % 60).padStart(2, '0');
        $('ppTime').classList.toggle('is-low', sec <= 10);
        if (sec <= 10 && sec > 0 && sec !== lastTick) { lastTick = sec; play('tick'); }
        if (left <= 0) finish('Süre doldu.');
    }

    // Sıradaki açık harf: önce ileri, son harften sonra başa dönüp pas geçilenler
    function next() {
        for (let step = 1; step <= questions.length; step++) {
            const i = (cur + step + questions.length) % questions.length;
            if (state[i] === 'todo' || state[i] === 'pass') {
                cur = i;
                ask();
                return;
            }
        }
        finish(count('ok') === questions.length ? 'Hepsini bildin!' : 'Bütün harfler bitti.');
    }

    function ask() {
        const q = questions[cur];
        $('ppClue').textContent = q.clue;
        $('ppHint').textContent = q.letter + ' ile başlayan' + ', ' + q.answer.length + ' harf';
        input.value = '';
        input.focus({ preventScroll: true });
        paint();
    }

    function say(text, kind) {
        $('ppFeedback').textContent = text;
        $('ppFeedback').className = 'pp-feedback' + (kind ? ' is-' + kind : '');
    }

    function answer() {
        if (!running) return;
        const text = input.value;
        const typed = plain(text);
        if (!typed) { input.focus(); return; }
        if (typed === 'pas') return pass();

        const q = questions[cur];
        if (isRight(q, text)) {
            state[cur] = 'ok';
            play('ok');
            say('Doğru: ' + q.answer, 'ok');
        } else {
            state[cur] = 'bad';
            given[cur] = text.trim();
            play('bad');
            say('Yanlış. Doğrusu: ' + q.answer, 'bad');
        }
        next();
    }

    function pass() {
        if (!running) return;
        state[cur] = 'pass';
        play('pass');
        say(count('todo') + count('pass') === 1 ? 'Geriye yalnızca bu harf kaldı.' : questions[cur].letter + ' harfini pas geçtin.');
        next();
    }

    function finish(reason) {
        if (!running) return;
        running = false;
        clearInterval(timer);
        const used = Math.min(total / 1000, Math.round((total - Math.max(0, deadline - performance.now())) / 1000));
        const ok = count('ok');
        cur = -1;
        paint();
        play('end');

        $('ppPlay').hidden = true;
        $('ppScore').hidden = true;
        $('ppOver').hidden = false;
        $('ppResult').hidden = false;
        $('ppFinal').textContent = ok + ' / ' + questions.length;
        $('ppFinalText').textContent = reason;
        say(ok + ' doğru, ' + count('bad') + ' yanlış, ' + (count('todo') + count('pass')) + ' boş.');
        list();
        $('ppFinal').focus({ preventScroll: true });
        save(ok, used);
    }

    function list() {
        $('ppAnswers').replaceChildren(...questions.map((q, i) => {
            const li = document.createElement('li');
            li.className = 'is-' + state[i];
            const letter = document.createElement('span');
            letter.className = 'pp-answer-letter';
            letter.textContent = q.letter;
            const body = document.createElement('span');
            const word = document.createElement('strong');
            word.lang = 'en';
            word.textContent = q.answer;
            body.append(word, ' ' + q.clue);
            const mark = document.createElement('span');
            mark.className = 'pp-answer-mark';
            mark.textContent = state[i] === 'ok' ? 'Doğru' : state[i] === 'bad' ? 'Senin cevabın: ' + given[i] : 'Boş';
            li.append(letter, body, mark);
            return li;
        }));
    }

    async function save(correct, seconds) {
        try {
            const body = new URLSearchParams({ round: root.dataset.round, correct, seconds });
            if (token) body.append('__RequestVerificationToken', token);
            const res = await fetch(root.dataset.resultUrl, { method: 'POST', body });
            if (!res.ok) throw new Error(res.status);
            const best = await res.json();
            if (running) return;   // bu arada yeni oyun başladı
            $('ppFinalText').textContent += best.plays > 1 && best.bestCorrect === correct && best.bestSeconds === seconds
                ? ' Bu turdaki en iyi sonucun!' : best.plays > 1 ? ' En iyin: ' + best.bestCorrect + '.' : '';
        } catch {
            if (!running) say('Sonuç kaydedilemedi, bağlantını kontrol et.', 'bad');
        }
    }

    // ---------------- Olaylar ----------------
    $('ppStart').addEventListener('click', start);
    $('ppAgain').addEventListener('click', start);
    $('ppPass').addEventListener('click', pass);
    $('ppFinish').addEventListener('click', () => finish('Oyunu bitirdin.'));
    $('ppPlay').addEventListener('submit', e => { e.preventDefault(); answer(); });
    // Telefonda düğmeye basınca klavye kapanmasın
    $('ppPlay').querySelectorAll('button').forEach(b => b.addEventListener('pointerdown', e => e.preventDefault()));
    $('ppSound').addEventListener('click', () => {
        soundOn = !soundOn;
        try { localStorage.setItem('pasaparola-sound', soundOn ? 'on' : 'off'); } catch { /* yoksay */ }
        showSound();
        if (soundOn) { openAudio(); play('ok'); }
    });

    state = questions.map(() => 'todo');
    given = questions.map(() => '');
    showSound();
    paint();
})();
