// Speaking canlı sınav.
// Sınavı bu sayfa yönetir; yapay zekâ sadece görevlinin sesidir (her cümleyi "[EXAMINER NOTE] Say exactly ..." ile alır).
//   - Sorular senaryodan sırayla sorulur (data-script): Part 1, Part 2 (kart, 1 dk hazırlık, en fazla 2 dk konuşma,
//     kapanış sorusu), Part 3, kapanış.
//   - Aday sustuğunda (konuşma algılama) ya da "Cevabım bitti"ye basınca sıradaki soruya geçilir.
//   - Cevap süresi sınırı: Part 1'de 35, Part 3'te 50 sn (beklenen ~30 / ~45 sn); aşılırsa görevli kibarca sözü keser.
//   - "Tekrar eder misiniz?" isteğinde soru bir kez tekrarlanır; Türkçe kısa cevapta İngilizce cevap istenir.
// Bitince konuşma dökümü sunucuya gönderilir ve puanlanır.
(function () {
    'use strict';

    const app = document.getElementById('speakingApp');
    if (!app) return;

    const script = JSON.parse(app.dataset.script);

    const CFG = {
        part1Length: 240,       // Part 1 en fazla 4 dk; dolunca kalan sorular atlanır
        part1MaxQuestions: 8,   // isim sorusu hariç en fazla 8 soru (kısa cevaplarda 4 dk dolmadan biter)
        part3Length: 300,       // Part 3 en fazla 5 dk; dolunca kapanış cümlesiyle sınav biter
        part3MaxQuestions: 8,   // en fazla 8 soru (kısa cevaplarda 5 dk dolmadan biter)
        part2Prep: 60,          // Part 2 hazırlık
        part2Talk: 120,         // Part 2 en fazla konuşma
        part2MinTalk: 30,       // bundan önce kısa sessizlik "bitti" sayılmaz
        part2SilenceEnd: 7,     // Part 2'de bu kadar sessizlik = aday bitirdi
        noAnswerTimeout: 15,    // soru sonrası hiç konuşmazsa sıradakine geç
        endOfAnswerPause: 1.2,  // aday sustuktan sonra bu kadar bekle (devam ederse geçme)
        maxTotal: Number(app.dataset.maxSeconds) || 1080
    };

    const ACKS = ['Thank you.', 'OK.', 'Right.', 'Thank you.'];
    // Süre aşılınca sözü kesme cümleleri (sırayla, aynı cümle art arda tekrarlanmasın)
    const INTERRUPTS = ["Thank you, that's fine.", 'OK, thank you.', 'Right, thank you.'];
    let interruptIndex = 0;

    const $ = id => document.getElementById(id);
    const ui = {
        gate: $('gate'), startBtn: $('startBtn'), gateError: $('gateError'), checkLevel: $('checkLevel'),
        phaseLabel: $('phaseLabel'), phaseTime: $('phaseTime'),
        examinerCard: $('examinerCard'), examinerState: $('examinerState'),
        micLevel: $('micLevel'), answerInfo: $('answerInfo'), answerTime: $('answerTime'), answerCap: $('answerCap'),
        doneBtn: $('doneBtn'), cueCard: $('cueCard'), cardStatus: $('cardStatus'), hint: $('hint'),
        finishBtn: $('finishBtn'), finishDialog: $('finishDialog'),
        audio: $('examinerAudio'), form: $('submitForm')
    };
    const token = ui.form.querySelector('input[name="__RequestVerificationToken"]').value;

    // ---------- Durum ----------
    let pc = null, dc = null, stream = null, micTrack = null;
    // state: idle | examiner | answering | prep | talk | done
    let state = 'idle';
    let part = 1, p1 = 0, p3 = 0, ackIndex = 0;
    let current = null;                 // { text, cap } şu an cevaplanan soru
    let repeated = false, askedEnglish = false;
    let afterExaminer = null;           // görevli konuşmayı bitirince çalışacak adım
    let testStartedAt = 0, partStartedAt = 0;
    let listenSince = 0, answerStartedAt = 0, gotAnswer = false;
    let talkStartedAt = 0;
    let examinerSpeaking = false, candidateSpeaking = false, lastSilenceAt = 0;
    let advanceTimer = 0, prepTimer = 0, tickTimer = 0, examinerSince = 0;
    // Dinleme bittikten hemen sonra gelen kayıtlar (düğme / süre sınırı ile bitirilen cevap) da adaya ait sayılır
    let listenEndedAt = 0, listenPart = 1;
    let finishing = false;

    // Döküm: item_id -> { seq, role, part, text }
    const items = new Map();
    let seq = 0;

    // ---------- Yardımcılar ----------
    const now = () => Date.now();
    const secs = since => (now() - since) / 1000;
    const fmt = s => { s = Math.max(0, Math.round(s)); return Math.floor(s / 60) + ':' + String(s % 60).padStart(2, '0'); };
    const send = obj => { if (dc && dc.readyState === 'open') dc.send(JSON.stringify(obj)); };
    const ack = () => ACKS[ackIndex++ % ACKS.length];
    const words = text => (text.match(/[\p{L}\p{N}']+/gu) || []).length;

    function setLabel(label) {
        ui.phaseLabel.textContent = label;
        for (const li of document.querySelectorAll('.sp-steps li')) {
            const n = Number(li.dataset.step);
            li.classList.toggle('is-active', n === part && state !== 'done');
            li.classList.toggle('is-done', n < part || state === 'done');
        }
    }

    function setExaminer(mode, text) {
        ui.examinerCard.dataset.state = mode;
        ui.examinerState.textContent = text;
    }

    // Görevliye bir cümle söylet; bitince next() çalışır
    function speak(text, next) {
        clearTimeout(advanceTimer);
        markListenEnd();
        state = 'examiner';
        examinerSince = now();
        afterExaminer = next || null;
        // Görevli konuşurken mikrofon kapalı: adayın sesi görevlinin cümlesini kesmesin, yankı cevap sanılmasın
        if (micTrack) micTrack.enabled = false;
        candidateSpeaking = false;
        ui.doneBtn.hidden = true;
        ui.answerInfo.hidden = true;
        setExaminer('speaking', 'Konuşuyor…');
        send({ type: 'conversation.item.create', item: { type: 'message', role: 'user', content: [{ type: 'input_text', text: '[EXAMINER NOTE] Say exactly: "' + text + '"' }] } });
        send({ type: 'response.create' });
    }

    // Aday dinlenirken çağrılırsa: dinlemenin bittiği anı ve o anki bölümü sakla.
    // next() bunu bölüm değişmeden önce çağırır; böylece geç gelen son cevap doğru bölüme yazılır.
    function markListenEnd() {
        if (state === 'answering' || state === 'talk') {
            listenEndedAt = now();
            listenPart = part;
            state = 'closing-answer';
        }
    }

    function registerItem(id, role) {
        if (!id || items.has(id)) return items.get(id);
        const entry = { seq: ++seq, role, part, text: '', at: now() };
        items.set(id, entry);
        return entry;
    }

    // ---------- Senaryo akışı ----------
    function ask(step, prefix) {
        current = step;
        repeated = false;
        askedEnglish = false;
        speak((prefix ? prefix + ' ' : '') + step.text, startAnswering);
    }

    function startAnswering() {
        state = 'answering';
        listenSince = now();
        answerStartedAt = candidateSpeaking ? now() : 0;   // görevli bitmeden konuşmaya başladıysa
        gotAnswer = false;
        ui.doneBtn.hidden = false;
        ui.answerCap.textContent = fmt(current.cap);
        setExaminer('listening', 'Seni dinliyor');
    }

    // Sıradaki adım. interrupted: süre aşıldığı için görevli sözü kesiyor
    function next(interrupted) {
        clearTimeout(advanceTimer);
        if (finishing) return;
        markListenEnd();                        // bölüm değişmeden önce
        // Teşekkür sözü sadece gerçekten söylenecekse seçilir (açılış cümlesinde sıra harcanmasın)
        const prefix = () => interrupted ? INTERRUPTS[interruptIndex++ % INTERRUPTS.length] : ack();

        if (part === 1) {
            if (p1 === 0) {
                ask(script.part1[p1++], '');    // açılış: "Good morning..."
            } else if (p1 < script.part1.length && p1 - 1 < CFG.part1MaxQuestions && secs(partStartedAt) < CFG.part1Length) {
                ask(script.part1[p1++], prefix());
            } else {
                startPart2(prefix());
            }
        } else if (part === 2) {
            startPart3(prefix());               // kapanış sorusu cevaplandı
        } else if (part === 3) {
            if (p3 < script.part3.length && p3 < CFG.part3MaxQuestions && secs(partStartedAt) < CFG.part3Length) {
                ask(script.part3[p3++], prefix());
            } else {
                endTest(prefix());
            }
        }
    }

    function startPart2(prefix) {
        part = 2;
        partStartedAt = now();
        setLabel('Part 2');
        ui.cueCard.hidden = false;
        ui.cardStatus.textContent = 'Görevli konu kartını okuyor.';
        ui.hint.textContent = 'Konu kartını oku. Görevli kartı okuduktan sonra 1 dakika hazırlanacaksın.';
        speak(prefix + ' ' + script.part2Intro, startPreparation);
    }

    function startPreparation() {
        state = 'prep';
        setLabel('Part 2 · hazırlık');
        micTrack.enabled = false;              // hazırlıkta mikrofon kapalı
        ui.cardStatus.textContent = 'Hazırlık zamanı. İstersen not alabilirsin.';
        ui.hint.textContent = 'Hazırlık süresi bitince görevli seni konuşmaya davet edecek.';
        setExaminer('idle', 'Hazırlanmanı bekliyor');
        clearTimeout(prepTimer);
        prepTimer = setTimeout(() => {
            send({ type: 'input_audio_buffer.clear' });
            micTrack.enabled = true;
            setLabel('Part 2 · konuşma');
            ui.cardStatus.textContent = '';
            speak(script.part2Start, startTalk);
        }, CFG.part2Prep * 1000);
    }

    function startTalk() {
        state = 'talk';
        talkStartedAt = 0;
        listenSince = now();
        lastSilenceAt = now();
        ui.doneBtn.hidden = false;
        ui.cardStatus.textContent = 'Konuşma zamanı.';
        ui.hint.textContent = 'Konu hakkında konuş. Süre dolunca görevli seni durduracak; bitirdiğinde "Cevabım bitti"ye basabilirsin.';
        setExaminer('listening', 'Seni dinliyor');
    }

    function endTalk(interrupted) {
        if (state !== 'talk') return;
        if (interrupted) send({ type: 'input_audio_buffer.commit' });
        markListenEnd();
        ui.cardStatus.textContent = '';
        setLabel('Part 2');
        ask(script.part2Rounding, 'Thank you.');
    }

    function startPart3(prefix) {
        part = 3;
        partStartedAt = now();
        p3 = 0;
        setLabel('Part 3');
        ui.cueCard.hidden = true;
        ui.hint.textContent = 'Görevlinin sorularını açıklayarak, örnek vererek cevapla.';
        ask(script.part3[p3++], prefix);
    }

    function endTest(prefix) {
        part = 3;
        speak(prefix + ' ' + script.closing, () => setTimeout(finish, 600));
    }

    // Aday cevabını bitirdi mi? Kısa bir bekleme: tekrar konuşmaya başlarsa geçme
    function scheduleAdvance() {
        clearTimeout(advanceTimer);
        advanceTimer = setTimeout(() => {
            if (state === 'answering' && !candidateSpeaking) next(false);
        }, CFG.endOfAnswerPause * 1000);
    }

    // Adayın söylediğine bak: tekrar isteği, başka dil, gürültü, ya da gerçek cevap
    function onCandidateText(entry) {
        if (state !== 'answering' || !entry) return;
        const text = entry.text || '';
        const n = words(text);

        if (!gotAnswer && n <= 12 && /\b(repeat|again|pardon|didn'?t (understand|catch|get)|one more time|say that)\b/i.test(text) && !repeated) {
            repeated = true;
            speak('Of course. ' + current.text, startAnswering);
            return;
        }
        // Türkçe cevap: harflere değil Türkçe kelimelere bakılır (isimlerde ğ, ı, ş olabilir); isim sorusunda bakılmaz
        const turkish = (text.toLocaleLowerCase('tr').match(/(?:^|[\s,.?!])(ne|bir|ve|bu|evet|hayır|nasıl|anlamadım|tekrar|benim|adım|soru|detaylısı|sence|yani|şey)(?=[\s,.?!]|$)/g) || []).length;
        if (!gotAnswer && current !== script.part1[0] && n <= 10 && turkish >= 1 && turkish * 3 >= n && !askedEnglish) {
            askedEnglish = true;
            speak('Could you answer in English, please? ' + current.text, startAnswering);
            return;
        }
        if (n < 2 && !gotAnswer) {
            entry.ignored = true;              // "OK", "E?" gibi gürültü: cevap sayılmaz
            return;
        }

        gotAnswer = true;
        if (!candidateSpeaking) scheduleAdvance();
    }

    // ---------- Mikrofon seviyesi ----------
    function meter(s, bars) {
        const ctx = new (window.AudioContext || window.webkitAudioContext)();
        const an = ctx.createAnalyser();
        an.fftSize = 512;
        ctx.createMediaStreamSource(s).connect(an);
        const data = new Uint8Array(an.fftSize);
        (function loop() {
            an.getByteTimeDomainData(data);
            let peak = 0;
            for (const v of data) peak = Math.max(peak, Math.abs(v - 128));
            const level = micTrack && !micTrack.enabled ? 0 : Math.min(1, peak / 60);
            for (const b of bars) b.style.width = (level * 100).toFixed(0) + '%';
            requestAnimationFrame(loop);
        })();
    }

    // ---------- Bağlantı ----------
    async function start() {
        ui.startBtn.disabled = true;
        ui.gateError.hidden = true;
        ui.startBtn.textContent = 'Bağlanıyor…';

        try {
            stream = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true } });
        } catch {
            return fail('Mikrofona erişilemedi. Tarayıcının adres çubuğundaki izinlerden mikrofona izin verip tekrar dene.');
        }
        micTrack = stream.getAudioTracks()[0];
        meter(stream, [ui.micLevel, ui.checkLevel]);

        let secret;
        try {
            const res = await fetch(app.dataset.sessionUrl, { method: 'POST', headers: { 'RequestVerificationToken': token } });
            const body = await res.json().catch(() => ({}));
            if (!res.ok) return fail(body.error || 'Sınav görevlisine bağlanılamadı.');
            secret = body.value;
        } catch {
            return fail('Sunucuya ulaşılamadı. İnternet bağlantını kontrol et.');
        }

        try {
            pc = new RTCPeerConnection();
            pc.ontrack = e => { ui.audio.srcObject = e.streams[0]; };
            pc.addTrack(micTrack, stream);

            dc = pc.createDataChannel('oai-events');
            dc.onmessage = e => handle(JSON.parse(e.data));
            dc.onopen = begin;

            const offer = await pc.createOffer();
            await pc.setLocalDescription(offer);

            const sdp = await fetch('https://api.openai.com/v1/realtime/calls', {
                method: 'POST',
                body: offer.sdp,
                headers: { 'Authorization': 'Bearer ' + secret, 'Content-Type': 'application/sdp' }
            });
            if (!sdp.ok) return fail('Ses bağlantısı kurulamadı (' + sdp.status + ').');
            await pc.setRemoteDescription({ type: 'answer', sdp: await sdp.text() });

            pc.onconnectionstatechange = () => {
                if (['failed', 'disconnected'].includes(pc.connectionState) && !finishing) {
                    setExaminer('idle', 'Bağlantı koptu. Şimdiye kadarki konuşman kaydedilecek.');
                    setTimeout(finish, 2500);
                }
            };
        } catch {
            return fail('Ses bağlantısı kurulamadı.');
        }
    }

    function fail(message) {
        ui.gateError.textContent = message;
        ui.gateError.hidden = false;
        ui.startBtn.disabled = false;
        ui.startBtn.textContent = 'Tekrar dene';
        if (pc) { pc.close(); pc = null; }
    }

    function begin() {
        ui.gate.hidden = true;
        ui.finishBtn.disabled = false;
        ui.audio.play().catch(() => { });
        testStartedAt = partStartedAt = now();
        part = 1;
        setLabel('Part 1');
        tickTimer = setInterval(tick, 250);
        next(false);                            // açılış cümlesi
    }

    // ---------- Sunucu olayları ----------
    function handle(ev) {
        switch (ev.type) {
            case 'response.created':
                examinerSpeaking = true;
                break;

            case 'response.output_item.added':
                if (ev.item && ev.item.type === 'message' && ev.item.role === 'assistant' && ev.item.phase !== 'commentary')
                    registerItem(ev.item.id, 'examiner');
                break;

            case 'response.output_audio_transcript.done': {
                const entry = items.get(ev.item_id);
                if (entry) entry.text = ev.transcript || '';
                break;
            }

            case 'output_audio_buffer.stopped':
            case 'output_audio_buffer.cleared':   // ses yarıda kesildiyse de "bitti" say
                if (state === 'examiner') examinerFinished();
                break;

            case 'input_audio_buffer.speech_started':
                candidateSpeaking = true;
                clearTimeout(advanceTimer);
                if (state === 'answering' && !answerStartedAt) answerStartedAt = now();
                if (state === 'talk' && !talkStartedAt) talkStartedAt = now();
                break;

            case 'input_audio_buffer.speech_stopped':
                candidateSpeaking = false;
                lastSilenceAt = now();
                break;

            case 'input_audio_buffer.committed':
                // Görevli konuşurken ya da hazırlıkta algılanan sesler (yankı, mırıldanma) dökümden çıkarılır.
                // Düğmeyle ya da süre sınırıyla bitirilen cevabın kaydı birkaç yüz ms gecikmeli gelir: onu da al.
                if (state === 'answering' || state === 'talk') {
                    registerItem(ev.item_id, 'candidate');
                } else if (now() - listenEndedAt < 3000) {
                    const entry = registerItem(ev.item_id, 'candidate');
                    if (entry) {
                        entry.part = listenPart;
                        // Görevlinin sıradaki cümlesi bu kayıttan önce gelmişse, cevap o cümlenin önüne yazılır
                        const nextExaminer = Array.from(items.values())
                            .filter(e => e.role === 'examiner' && e.at >= listenEndedAt && e.seq < entry.seq)
                            .sort((a, b) => a.seq - b.seq)[0];
                        if (nextExaminer) entry.order = nextExaminer.seq - 0.5;
                    }
                }
                break;

            case 'conversation.item.input_audio_transcription.completed': {
                const entry = items.get(ev.item_id);
                if (entry) {
                    entry.text = (ev.transcript || '').trim();
                    onCandidateText(entry);
                }
                break;
            }

            case 'error':
                console.warn('Realtime:', ev.error && ev.error.message);
                break;
        }
    }

    function examinerFinished() {
        examinerSpeaking = false;
        send({ type: 'input_audio_buffer.clear' });   // görevli konuşurken toplanan sesleri at
        if (micTrack && !finishing) micTrack.enabled = true;   // hazırlık başlıyorsa startPreparation tekrar kapatır
        const fn = afterExaminer;
        afterExaminer = null;
        if (fn) fn();
    }

    // ---------- Zamanlayıcı ----------
    function tick() {
        if (state === 'idle' || state === 'done') return;
        const total = secs(testStartedAt);
        if (total >= CFG.maxTotal && !finishing) { finish(); return; }

        // Part 2'de süre gösterilmez (gerçek sınavdaki gibi); diğer bölümlerde bölüm süresi
        ui.phaseTime.textContent = part === 2 ? '' : fmt(secs(partStartedAt));

        // Yedek: görevlinin "bitti" sinyali gelmezse takılı kalma
        if (state === 'examiner' && secs(examinerSince) > 45) { examinerFinished(); return; }

        if (state === 'answering') {
            if (answerStartedAt) {
                const elapsed = secs(answerStartedAt);
                ui.answerInfo.hidden = false;
                ui.answerTime.textContent = fmt(elapsed);
                ui.answerInfo.classList.toggle('is-low', current.cap - elapsed <= 10);
                if (elapsed >= current.cap) {
                    send({ type: 'input_audio_buffer.commit' });
                    next(true);
                }
            } else if (!candidateSpeaking && secs(listenSince) >= CFG.noAnswerTimeout) {
                next(false);                    // hiç cevap gelmedi
            }
        } else if (state === 'talk') {
            const talked = talkStartedAt ? secs(talkStartedAt) : 0;
            const silence = candidateSpeaking ? 0 : secs(lastSilenceAt);
            if (talked >= CFG.part2Talk) endTalk(true);
            else if (silence >= (talked >= CFG.part2MinTalk ? CFG.part2SilenceEnd : CFG.noAnswerTimeout)) endTalk(false);
        }
    }

    // ---------- Bitiş ----------
    function transcript() {
        return Array.from(items.values())
            .filter(e => !e.ignored && e.text && e.text.trim())
            .sort((a, b) => (a.order ?? a.seq) - (b.order ?? b.seq))
            .map(e => ({ role: e.role, part: e.part, text: e.text.trim() }));
    }

    async function finish() {
        if (finishing) return;
        finishing = true;
        state = 'done';
        clearInterval(tickTimer);
        clearTimeout(prepTimer);
        clearTimeout(advanceTimer);
        setLabel('Sınav bitti');
        ui.phaseTime.textContent = fmt(secs(testStartedAt));
        ui.doneBtn.hidden = true;
        ui.answerInfo.hidden = true;
        setExaminer('idle', 'Sınav bitti. Değerlendirme için gönderiliyor…');
        ui.finishBtn.disabled = true;

        await new Promise(r => setTimeout(r, 2000));   // son cevabın yazıya dökülmesini bekle

        try { if (micTrack) micTrack.stop(); } catch { }
        try { if (pc) pc.close(); } catch { }

        $('transcriptJson').value = JSON.stringify(transcript());
        $('durationSeconds').value = String(Math.round(secs(testStartedAt)));
        window.removeEventListener('beforeunload', warnLeave);
        ui.form.submit();
    }

    function warnLeave(e) {
        if (state !== 'idle' && !finishing) e.preventDefault();
    }

    // ---------- Düğmeler ----------
    ui.startBtn.addEventListener('click', start);
    ui.doneBtn.addEventListener('click', () => {
        if (state === 'answering') { send({ type: 'input_audio_buffer.commit' }); next(false); }
        else if (state === 'talk') endTalk(true);
    });
    ui.finishBtn.addEventListener('click', () => ui.finishDialog.showModal());
    $('cancelFinish').addEventListener('click', () => ui.finishDialog.close());
    $('confirmFinish').addEventListener('click', () => { ui.finishDialog.close(); finish(); });
    window.addEventListener('beforeunload', warnLeave);

    if (!window.RTCPeerConnection || !navigator.mediaDevices) {
        fail("Tarayıcın canlı ses bağlantısını desteklemiyor. Chrome, Edge veya Firefox'un güncel bir sürümünü kullan.");
        ui.startBtn.disabled = true;
    }
})();
