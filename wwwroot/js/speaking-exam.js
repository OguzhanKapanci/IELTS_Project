// Speaking canlı sınav.
// Sınavı bu sayfa yönetir. Görevlinin cümleleri önceden seslendirilmiş dosyalardan çalınır (script.clips);
// dosyası olmayan cümleyi canlı model okur ("[EXAMINER NOTE] Say exactly ..."). Canlı bağlantı adayı dinler ve yazıya döker.
//   - Görevli konuşurken mikrofon kapalıdır: hoparlörden çıkan görevli sesi adayın cevabı sanılmaz.
//   - Başlamadan önce mikrofon testi: aday konuşup sesinin geldiği görülmeden "Sınava gir" açılmaz.
//   - Sorular senaryodan sırayla sorulur (data-script): Part 1, Part 2 (kart, 1 dk hazırlık, en fazla 2 dk konuşma,
//     gerekirse tek kapanış sorusu), Part 3, kapanış.
//   - Aday 3 sn sustuğunda (konuşma algılama) ya da "Cevabım bitti"ye basınca sıradaki soruya geçilir.
//   - Cevap süresi üst sınırı: Part 1'de 35, Part 3'te 45 sn (ölçü süre değil cümle sayısı ve doluluğu); aşılırsa görevli kibarca sözü keser.
//   - Part 2: aday 1:46'dan önce bitirirse bir kapanış sorusu sorulur; konuşma + kapanış cevabı en fazla 2:10.
//     2 dakika dolarsa ya da aday 1:46 ve üstü konuştuysa ek soru sorulmaz.
//   - "Tekrar eder misiniz?" isteğinde soru iki kez tekrarlanır; üçüncü istekte sıradaki soruya geçilir.
//   - Türkçe sözler cevap sayılmaz (yazıya dökmede [non-English]); görevli buna bir şey demez.
// Bitince konuşma dökümü ve cevap süreleri sunucuya gönderilir ve puanlanır.
(function () {
    'use strict';

    const app = document.getElementById('speakingApp');
    if (!app) return;

    const script = JSON.parse(app.dataset.script);

    const CFG = {
        part1Length: 300,       // Part 1 en fazla 5 dk; dolunca kalan sorular atlanır
        part1MaxQuestions: 8,   // isim sorusu hariç en fazla 8 soru
        part3Length: 300,       // Part 3 en fazla 5 dk; dolunca kapanış cümlesiyle sınav biter
        part3MaxQuestions: 8,   // en fazla 8 soru
        part2Prep: 60,          // Part 2 hazırlık
        part2Talk: 120,         // Part 2 en fazla konuşma
        part2FollowUpFrom: 106, // bu kadar (1:46) ve üstü konuştuysa kapanış sorusu sorulmaz
        part2WithFollowUp: 130, // konuşma + kapanış cevabı toplamı en fazla 2:10
        part2MinTalk: 30,       // bundan önce kısa sessizlik "bitti" sayılmaz
        part2SilenceEnd: 8,     // Part 2'de bu kadar sessizlik = aday bitirdi
        noAnswerTimeout: 15,    // soru sonrası hiç konuşmazsa sıradakine geç
        stuckSilence: 6,        // yedek: konuşma algılama "sustu" demese de mikrofon bu kadar (sn) sessizse cevap bitti say
        endOfAnswerPause: 3,    // aday sustuktan sonra bu kadar (sn) sessizlik olunca geç; nefes alıp devam ederse geçme
        thinkingPause: 6,       // cevap yarım görünüyorsa (çok kısa ya da "because", "and" gibi bir bağlaçla bitiyorsa) bu kadar bekle
        shortAnswerWords: 8,    // bu kadar İngilizce kelimeden kısa cevap henüz yarım sayılır
        voiceLevel: 0.15,       // mikrofon testi: bu seviyenin üstü "ses var"
        voiceNeededMs: 600,     // mikrofon testi: toplam bu kadar ses duyulunca başarılı
        voiceTestMs: 8000,      // mikrofon testi: bu sürede ses gelmezse başarısız
        pauseLevel: 0.06,       // bu seviyenin altı sessizlik sayılır (duraksama ölçümü)
        pauseMin: 2,            // cevabın ortasında bu kadar (sn) sessizlik = uzun duraksama
        examinerRate: 1.12,     // hazır seslerin çalma hızı (perde değişmez); ses 0.85 hızında üretildi, biraz yavaş geliyordu
        maxTotal: Number(app.dataset.maxSeconds) || 1080
    };

    // Görevlinin kalıp cümleleri sunucudan gelir (hazır ses dosyaları da aynı metinlerle üretilir)
    const PH = script.phrases;
    const ACKS = PH.acks;
    // Süre aşılınca sözü kesme cümleleri (sırayla, aynı cümle art arda tekrarlanmasın)
    const INTERRUPTS = PH.interrupts;
    let interruptIndex = 0;
    // Metin -> hazır ses dosyası (bu denemenin görevlisinin sesiyle)
    const CLIPS = script.clips || {};

    const $ = id => document.getElementById(id);
    const ui = {
        gate: $('gate'), startBtn: $('startBtn'), gateError: $('gateError'), checkLevel: $('checkLevel'),
        micTest: $('micTest'), micBtn: $('micBtn'), retryBtn: $('retryBtn'), micStatus: $('micStatus'),
        phaseLabel: $('phaseLabel'), phaseTime: $('phaseTime'),
        examinerCard: $('examinerCard'), examinerState: $('examinerState'),
        micLevel: $('micLevel'), answerInfo: $('answerInfo'), answerTime: $('answerTime'), answerCap: $('answerCap'),
        doneBtn: $('doneBtn'), cueCard: $('cueCard'), cardStatus: $('cardStatus'), hint: $('hint'),
        cardTimer: $('cardTimer'), cardTimerLabel: $('cardTimerLabel'), cardTimerValue: $('cardTimerValue'),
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
    let repeats = 0;                    // bu soru için kaç kez tekrar istendi (en fazla MAX_REPEATS kez tekrarlanır)
    const MAX_REPEATS = 3;              // soru en az 4 kez okunur (ilk okuma + 3 tekrar); 4. istekte sıradakine geçilir
    // Yazıya dökme modelinin kendi talimatını geri yazdığı satırlar
    const PROMPT_ECHO_RE = /transcribe (the|only)|exactly as spoken|\[non-english\] (for|instead)|turkish learner of english|keep (place )?names|an english speaking exam/i;
    // İngilizce tekrar istekleri ("Can you repeat the question?", "Sorry, I didn't catch that", "Pardon?").
    // Türkçe sözler yazıya dökülürken [non-English] olur; onlar tekrar isteği sayılmaz.
    // "again" tek başına aranmaz ("I visit my family again" bir cevaptır): "say it again", "ask again", "again, please?" gibi
    // Sunucudaki SpeakingLength.RepeatRequest ile aynı kalıp
    const REPEAT_RE = /\b(repeat|pardon|rephrase|paraphrase|(say|ask|read|tell|explain|put)\b[^.!?]{0,20}\b(again|another way|differently|simpler|more simply)|explain (the question|that question|this question|what you mean|(it|that|this) (again|to me|please))|you (ask|say|read|tell me) (the|that|this|your) question|didn'?t (understand|catch|get|hear)|don'?t (understand|get it)|one more time|once more|say (that|it)|come again|last word|what (was|is) the question|what do you mean|what does .+ mean)\b|\bagain,? ?(please)? ?\?|^\s*(sorry|excuse me|what)\s*\??\s*$/i;
    let notAnswered = false;            // dördüncü kez tekrar istendi: görevli sıradakine geçer, süre ortalamaya girmez
    let afterExaminer = null;           // görevli konuşmayı bitirince çalışacak adım
    let testStartedAt = 0, partStartedAt = 0, prepStartedAt = 0;
    let listenSince = 0, answerStartedAt = 0, gotAnswer = false;
    let talkStartedAt = 0, talkSpeechAt = 0;   // Part 2: konuşma süresinin başladığı an / adayın ilk konuştuğu an
    let examinerSpeaking = false, candidateSpeaking = false, lastSilenceAt = 0;
    // Konuşma algılama "sustu" sinyalini adayın gerçekten sustuğu andan biraz sonra gönderir.
    // Olaylardaki ses zamanı (audio_*_ms, oturumun başından beri) ile saatimiz arasındaki fark: gerçek susma anını hesaplamak için
    let audioClockOffset = null;
    let speechStartMs = 0, lastUtteranceMs = 0;   // son konuşma parçasının uzunluğu (ses zamanıyla)
    let vadSilenceAt = 0;               // konuşma algılamanın bildirdiği susma anı (temkinli tahmin)
    let lastLoudAt = 0;                 // cevap sırasında mikrofonda son ses duyulan an (yedek kontrol)
    let advanceTimer = 0, prepTimer = 0, tickTimer = 0, examinerSince = 0, voiceTimer = 0;
    let examinerMax = 45;               // görevlinin "bitti" sinyali gelmezse en fazla bu kadar (sn) beklenir
    let speakSeq = 0, localSeq = 0;
    // Dinleme bittikten hemen sonra gelen kayıtlar (düğme / süre sınırı ile bitirilen cevap) da adaya ait sayılır
    let listenEndedAt = 0, listenPart = 1;
    let finishing = false;
    let micLevelNow = 0;
    let pauses = 0, quietSince = 0;     // şu anki cevaptaki uzun duraksamalar

    // Cevap süreleri (puanlamada kısa cevap kesintisi ve sonuç sayfası için)
    const timing = { answers: [], part2TalkSeconds: null, part2FollowUp: false, part2FollowUpSeconds: null, part2Pauses: 0 };
    // OpenAI kullanımı (token): sınavın maliyetini ölçmek için sonuçla birlikte kaydedilir
    const usage = { responses: 0, realtimeInput: 0, realtimeCachedInput: 0, realtimeAudioInput: 0, realtimeOutput: 0, realtimeAudioOutput: 0, transcriptionInput: 0, transcriptionOutput: 0 };
    timing.usage = usage;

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

    // Yazıya dökme modeli Türkçe cümleleri bazen işaretlemeden yazar. Cümlenin çoğu Türkçe ise [non-English] yapılır;
    // İngilizce cümledeki tek bir Türkçe isim ("My name is Oğuzhan", "Antalya") olduğu gibi kalır.
    const TR_CHARS = /[çğışöüÇĞİŞÖÜ]/;
    const TR_WORDS = new Set(('ve bir bu şu o ne mi mı mu mü ben sen biz siz onlar var yok değil çok daha için gibi ama ile de da ki ' +
        'evet hayır tamam yani şey bakalım buraya burada orada nasıl neden niye hani işte acaba belki şimdi sonra önce ' +
        'kadar olarak oldu olur en yaptım yapıyorum diyorum biliyorum bilmiyorum anladın anlamadım abi kanka bro').split(' '));
    function markNonEnglish(text) {
        if (!text) return text;
        const parts = text.match(/[^.!?]+[.!?]*\s*/g) || [text];
        const out = parts.map(sentence => {
            const tokens = sentence.toLowerCase().match(/[\p{L}']+/gu) || [];
            if (tokens.length === 0) return sentence;
            const turkish = tokens.filter(t => TR_CHARS.test(t) || TR_WORDS.has(t)).length;
            return turkish >= 2 && turkish / tokens.length >= 0.5 ? '[non-English] ' : sentence;
        });
        return out.join('').replace(/(\[non-English\]\s*)+/g, '[non-English] ').trim();
    }

    // Konuşmanın bittiği an: aday hâlâ konuşuyorsa şimdi, sustuysa son sessizliğin başladığı an
    function spokenSeconds(startedAt) {
        if (!startedAt) return 0;
        const end = candidateSpeaking || lastSilenceAt < startedAt ? now() : lastSilenceAt;
        return Math.max(0, (end - startedAt) / 1000);
    }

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

    function showCardTimer(label, seconds) {
        ui.cardTimer.hidden = false;
        ui.cardTimerLabel.textContent = label;
        ui.cardTimerValue.textContent = fmt(seconds);
    }

    // ---------- Görevlinin hazır sesleri ----------
    // Sayfa açılınca bu denemenin ses dosyaları arka planda indirilir; sınavda beklemeden çalınır.
    const clipAudio = new Audio();
    clipAudio.preload = 'auto';
    const clipBlobs = new Map();        // adres -> Promise<blob adresi>
    function loadClip(url) {
        if (!clipBlobs.has(url)) {
            clipBlobs.set(url, fetch(url)
                .then(r => { if (!r.ok) throw new Error(r.status); return r.blob(); })
                .then(b => URL.createObjectURL(b))
                .catch(() => url));     // indirilemezse doğrudan adresten çalmayı dene
        }
        return clipBlobs.get(url);
    }
    Object.values(CLIPS).forEach(loadClip);

    // iPhone/iPad: ses ancak kullanıcı dokunduktan sonra çalabilir. "Sınava gir"e basılınca oynatıcıyı aç.
    function unlockClipAudio() {
        clipAudio.muted = true;
        clipAudio.src = 'data:audio/wav;base64,UklGRiQAAABXQVZFZm10IBAAAAABAAEAQB8AAIA+AAACABAAZGF0YQAAAAA=';
        clipAudio.play().then(() => { clipAudio.pause(); clipAudio.muted = false; }).catch(() => { clipAudio.muted = false; });
    }

    function playClip(url) {
        return loadClip(url).then(src => new Promise((resolve, reject) => {
            clipAudio.onended = () => resolve();
            clipAudio.onerror = () => reject(new Error('clip'));
            clipAudio.muted = false;
            clipAudio.src = src;
            clipAudio.preservesPitch = clipAudio.webkitPreservesPitch = true;
            clipAudio.defaultPlaybackRate = clipAudio.playbackRate = CFG.examinerRate;
            clipAudio.play().catch(reject);
        }));
    }

    function stopClip() {
        clipAudio.onended = clipAudio.onerror = null;
        try { clipAudio.pause(); } catch { }
    }

    // Görevliye bir cümle söylet; bitince next() çalışır.
    // segments: sırayla söylenecek parçalar (örn. ["Thank you.", "soru"]); her parçanın hazır ses dosyası varsa o çalınır.
    function speak(segments, next) {
        segments = (Array.isArray(segments) ? segments : [segments]).map(t => (t || '').trim()).filter(Boolean);
        const text = segments.join(' ');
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
        const mySeq = ++speakSeq;
        examinerMax = 45;

        const urls = segments.map(t => CLIPS[t]);
        if (urls.length && urls.every(Boolean)) {
            // Hazır ses: dökümde görevlinin cümlesi olarak yazılır; canlı model hiç konuşmaz (maliyet yok)
            const entry = registerItem('clip-' + (++localSeq), 'examiner');
            entry.text = text;
            examinerMax = 120;          // uzun konu kartı da sığsın; çalma bitince zaten geçilir
            (async () => {
                for (const url of urls) {
                    if (mySeq !== speakSeq || finishing) return;
                    await playClip(url);
                }
                await new Promise(r => setTimeout(r, 200));   // hoparlördeki son yankı sönsün, sonra mikrofon açılsın
                if (mySeq === speakSeq && state === 'examiner') examinerFinished();
            })().catch(() => {
                // Çalınamadı (dosya bozuk, tarayıcı engelledi): aynı cümleyi canlı model okusun
                if (mySeq !== speakSeq || state !== 'examiner') return;
                entry.ignored = true;
                speakLive(text);
            });
            return;
        }
        speakLive(text);
    }

    function speakLive(text) {
        examinerMax = 45;
        examinerSince = now();
        // Konuşmanın dışında (conversation: none) yanıt: model önceki bütün sesleri her seferinde yeniden okumaz.
        // Görevli zaten sadece verilen cümleyi okuyor; geçmişe ihtiyacı yok, maliyet de sınav boyunca katlanarak artmaz.
        send({
            type: 'response.create',
            response: {
                conversation: 'none',
                input: [{ type: 'message', role: 'user', content: [{ type: 'input_text', text: '[EXAMINER NOTE] Say exactly: "' + text + '"' }] }]
            }
        });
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

    // Biten cevabın süresini kaydet (isim sorusu hariç)
    function recordAnswer(cut) {
        if (state !== 'answering' || !current || notAnswered) return;
        const seconds = Math.round(Math.min(current.cap, cut ? current.cap : spokenSeconds(answerStartedAt)));
        if (part === 2) timing.part2FollowUpSeconds = seconds;
        else if (current !== script.part1[0]) timing.answers.push({ part, seconds, cut: !!cut, pauses });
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
        repeats = 0;
        speak([prefix, step.text], startAnswering);
    }

    function startAnswering() {
        state = 'answering';
        listenSince = now();
        answerStartedAt = candidateSpeaking ? now() : 0;   // görevli bitmeden konuşmaya başladıysa
        gotAnswer = false;
        notAnswered = false;
        pauses = 0;
        quietSince = 0;
        lastLoudAt = 0;
        ui.doneBtn.hidden = false;
        ui.answerCap.textContent = fmt(current.cap);
        setExaminer('listening', 'Seni dinliyor');
    }

    // Sıradaki adım. interrupted: süre aşıldığı için görevli sözü kesiyor
    function next(interrupted) {
        clearTimeout(advanceTimer);
        if (finishing) return;
        // Başka cevap gelmediyse tek kelimelik cevap da cevaptır: dökümden atılmasın (soru cevapsız sayılmasın)
        if (state === 'answering' && !notAnswered) {
            for (const e of items.values())
                if (e.oneWord && e.ignored && e.at >= listenSince - 1000) e.ignored = false;
        }
        recordAnswer(interrupted);
        markListenEnd();                        // bölüm değişmeden önce
        // Teşekkür sözü sadece gerçekten söylenecekse seçilir (açılış cümlesinde sıra harcanmasın)
        // İkinci kez anlaşılmayan soru: gerçek sınavdaki gibi "geçelim" denir, cevap verilmiş gibi teşekkür edilmez
        const prefix = () => interrupted ? INTERRUPTS[interruptIndex++ % INTERRUPTS.length]
            : notAnswered ? PH.moveOn : ack();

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
        // Gerçek sınavdaki gibi: kart, görevli konuyu tanıtırken değil hazırlık başlarken verilir
        ui.cueCard.hidden = true;
        ui.hint.textContent = 'Görevli konuyu tanıtıyor. Konu kartı 1 dakikalık hazırlık süren başlayınca açılacak.';
        speak([prefix, script.part2Intro], startPreparation);
    }

    // Hazırlık süresi görevli kartı okumayı bitirince başlar ve ekranda geri sayar
    function startPreparation() {
        state = 'prep';
        prepStartedAt = now();
        setLabel('Part 2 · hazırlık');
        micTrack.enabled = false;              // hazırlıkta mikrofon kapalı
        ui.cueCard.hidden = false;
        ui.cardStatus.textContent = 'Hazırlık zamanı. İstersen not alabilirsin.';
        ui.hint.textContent = 'Hazırlık süresi bitince görevli seni konuşmaya davet edecek. Konuşma süresi gerçek sınavdaki gibi ekranda gösterilmez; 2 dakika dolunca görevli seni durdurur.';
        showCardTimer('Hazırlık süresi', CFG.part2Prep);
        setExaminer('idle', 'Hazırlanmanı bekliyor');
        clearTimeout(prepTimer);
        prepTimer = setTimeout(() => {
            send({ type: 'input_audio_buffer.clear' });
            micTrack.enabled = true;
            ui.cardTimer.hidden = true;        // hazırlık süresi kaybolur
            setLabel('Part 2 · konuşma');
            ui.cardStatus.textContent = '';
            speak(script.part2Start, startTalk);
        }, CFG.part2Prep * 1000);
    }

    function startTalk() {
        state = 'talk';
        talkStartedAt = now();                  // 2 dakika görevli "başla" dediği anda başlar (aday konuşmasa da)
        talkSpeechAt = candidateSpeaking ? now() : 0;
        listenSince = now();
        lastSilenceAt = now();
        pauses = 0;
        quietSince = 0;
        ui.doneBtn.hidden = false;
        ui.cardStatus.textContent = 'Konuşma zamanı.';
        ui.hint.textContent = 'Konu hakkında konuş; kartın her maddesine dengeli zaman ayır. Süreyi kendin ayarla: 2 dakika dolunca görevli seni durduracak. Bitirdiğinde "Cevabım bitti"ye basabilirsin.';
        setExaminer('listening', 'Seni dinliyor');
    }

    // reason: 'time' (2 dk doldu) | 'button' (Cevabım bitti) | 'silence' (aday sustu)
    function endTalk(reason) {
        if (state !== 'talk') return;
        if (reason !== 'silence') send({ type: 'input_audio_buffer.commit' });
        const talked = reason === 'time' ? CFG.part2Talk : Math.min(CFG.part2Talk, spokenSeconds(talkStartedAt));
        timing.part2TalkSeconds = Math.round(talked);
        timing.part2Pauses = pauses;
        markListenEnd();
        ui.cardTimer.hidden = true;
        ui.cardStatus.textContent = '';
        setLabel('Part 2');

        // 2 dakika doldu ya da aday 1:46 ve üstü konuştu: ek soru yok
        if (reason === 'time' || talked >= CFG.part2FollowUpFrom) {
            startPart3(PH.thanks);
            return;
        }
        // Tek kapanış sorusu; cevabı da dahil Part 2 toplamı en fazla 2:10
        timing.part2FollowUp = true;
        const cap = Math.max(15, Math.round(CFG.part2WithFollowUp - talked));
        ask({ text: script.part2Rounding.text, cap }, PH.thanks);
    }

    function startPart3(prefix) {
        part = 3;
        partStartedAt = now();
        p3 = 0;
        setLabel('Part 3');
        ui.cueCard.hidden = true;
        ui.hint.textContent = 'Görevlinin sorularını açıklayarak, örnek vererek cevapla; her cevapta 6–7 dolu cümle hedefle.';
        ask(script.part3[p3++], prefix);
    }

    function endTest(prefix) {
        part = 3;
        speak([prefix, script.closing], () => setTimeout(finish, 600));
    }

    // Yazıya dökülemeyen konuşma dökümde böyle görünür; puanlamada cevap sayılır
    const UNCLEAR = '[unclear speech]';
    const TRAILING_RE = /(\b(and|but|because|so|or|like|the|a|an|to|of|that|which|when|if|um+|uh+|er+|erm|well|actually|also|then)|,|\.\.\.|…)\s*$/i;

    // Bu cevapta şimdiye kadar söylenenler (yazıya dökülmüş kısımlar)
    function answerText() {
        return Array.from(items.values())
            .filter(e => e.role === 'candidate' && e.at >= listenSince - 1000 && e.text && e.text !== UNCLEAR)
            .sort((a, b) => a.seq - b.seq)
            .map(e => e.text.replace(/\[non-english\]/gi, ' ').trim())
            .join(' ').trim();
    }

    // Cümle kurarken duraklayan adayı kesme: cevap çok kısaysa ya da bağlaçla / virgülle bitiyorsa daha uzun bekle
    function endPause() {
        const text = answerText();
        const unfinished = words(text) < CFG.shortAnswerWords || TRAILING_RE.test(text);
        return unfinished ? CFG.thinkingPause : CFG.endOfAnswerPause;
    }

    // Yedek kural (konuşma algılama takılırsa): mikrofon bu kadar sessiz kalınca geç.
    // Henüz cevap yoksa hiç konuşmamış aday gibi uzun beklenir.
    function stuckLimit() {
        if (!gotAnswer) return CFG.noAnswerTimeout;
        return endPause() + (candidateSpeaking ? 7 : 3);
    }

    // Aday cevabını bitirdi mi? Kısa bir bekleme: tekrar konuşmaya başlarsa geçme
    // Bekleme adayın sustuğu andan sayılır (yazıya dökmenin gecikmesi bekleme süresine eklenmez).
    // quick: üçüncü tekrar isteğinden sonra beklemeden geç
    // Sayaç adayın sustuğu anda başlar (yazıya dökmeyi beklemez). Süre dolduğunda son sözün yazısı
    // henüz gelmediyse onu bekler (tekrar isteği mi, cevap mı bilmek için); yazı gelince hemen karar verilir.
    function scheduleAdvance(quick) {
        clearTimeout(advanceTimer);
        const silentFor = lastSilenceAt ? now() - lastSilenceAt : 0;
        const wait = quick ? 400 : Math.max(150, endPause() * 1000 - silentFor);
        advanceTimer = setTimeout(() => {
            if (state !== 'answering' || candidateSpeaking) return;
            // Sessizlik başladıktan sonra mikrofonda yeniden ses var: aday duraklayıp devam ediyor olabilir.
            // Mikrofon tahminini bırak, konuşma algılamanın (daha geç) susma anına göre yeniden bekle.
            if (lastLoudAt > lastSilenceAt + 300 && lastSilenceAt < vadSilenceAt) {
                lastSilenceAt = vadSilenceAt;
                scheduleAdvance();
                return;
            }
            // Tekrar isteği kısadır; 5 sn'den uzun konuşma yazısı gelmeden de cevap sayılır (uzun konuşmanın yazısı geç gelir)
            if (transcriptPending()) {
                if (lastUtteranceMs < 5000) return;   // yazı gelince onCandidateText karar verir
                gotAnswer = true;
            }
            if (gotAnswer) next(false);
        }, wait);
    }

    // Bu cevapta yazıya dökülmesi beklenen bir söz var mı?
    function transcriptPending() {
        for (const e of items.values())
            if (e.role === 'candidate' && !e.done && e.at >= listenSince - 1000) return true;
        return false;
    }

    // Adayın söylediğine bak: tekrar isteği, başka dil, gürültü, ya da gerçek cevap
    function onCandidateText(entry) {
        if (state !== 'answering' || !entry) return;
        const text = entry.text || '';
        const n = words(text);

        // Tekrar isteği: soru üç kez tekrarlanır (sadece soru, konu girişi olmadan).
        // Dördüncü istekte görevli "geçelim" der; soru cevapsız kalır ve puanlamada cevapsız soru olarak değerlendirilir.
        if (!gotAnswer && n <= 12 && REPEAT_RE.test(text)) {
            if (repeats < MAX_REPEATS) {
                repeats++;
                speak([PH.repeat[(repeats - 1) % PH.repeat.length], current.repeat || current.text], startAnswering);
                return;
            }
            notAnswered = true;
            entry.ignored = true;              // dördüncü istek cevap değil: dökümde görevlinin "geçelim" cümlesi kalır
            gotAnswer = true;
            if (!candidateSpeaking) scheduleAdvance(true);
            return;
        }
        // Türkçe (ya da başka dilde) sözler yazıya dökülürken [non-English] diye işaretlenir.
        // Görevli bir şey demez; sadece İngilizce kısım cevap sayılır ("Antalya" gibi yer adları İngilizce cümlede kalır).
        const englishWords = words(text.replace(/\[non-english\]/gi, ' '));
        if (englishWords < 2 && !gotAnswer) {
            entry.ignored = true;              // "OK", "E?" ya da yalnızca Türkçe: cevap sayılmaz, dinlemeye devam
            // Tek İngilizce kelime ("Antalya."): aday devam etmezse cevap olarak dökümde kalır (bkz. next)
            if (englishWords === 1) entry.oneWord = true;
            return;
        }

        gotAnswer = true;
        if (!candidateSpeaking) scheduleAdvance();
    }

    // ---------- Mikrofon seviyesi ----------
    // Ses işleyicisi (AudioContext) düğmeye basıldığı anda, beklemeden oluşturulur ve çalıştırılır:
    // izin penceresinden sonra oluşturulursa tarayıcılar (özellikle iPhone/iPad Safari) onu askıda başlatır ve gösterge hiç oynamaz.
    let audioCtx = null;
    const audioNodes = [];              // düğümler bellekten silinmesin (Firefox'ta ölçüm sessizce duruyordu)

    function ensureAudio() {
        if (!audioCtx) {
            const AC = window.AudioContext || window.webkitAudioContext;
            if (!AC) return null;
            audioCtx = new AC();
        }
        if (audioCtx.state !== 'running') audioCtx.resume().catch(() => { });
        return audioCtx;
    }

    function meter(s, bars) {
        const ctx = ensureAudio();
        if (!ctx) return;
        const src = ctx.createMediaStreamSource(s);
        const an = ctx.createAnalyser();
        an.fftSize = 1024;
        an.smoothingTimeConstant = 0.2;
        src.connect(an);
        // Safari: hoparlöre bağlı olmayan düğümleri işlemez. Sesi kapalı bir kazançla bağla (kullanıcı kendini duymaz).
        const mute = ctx.createGain();
        mute.gain.value = 0;
        an.connect(mute);
        mute.connect(ctx.destination);
        audioNodes.push(src, an, mute);

        const data = new Uint8Array(an.fftSize);
        (function loop() {
            if (ctx.state === 'suspended') ctx.resume().catch(() => { });
            an.getByteTimeDomainData(data);
            let peak = 0;
            for (let i = 0; i < data.length; i++) {
                const v = Math.abs(data[i] - 128);
                if (v > peak) peak = v;
            }
            const level = micTrack && !micTrack.enabled ? 0 : Math.min(1, peak / 50);
            micLevelNow = level;
            for (const b of bars) b.style.width = (level * 100).toFixed(0) + '%';
            requestAnimationFrame(loop);
        })();
    }

    // ---------- Mikrofon testi ----------
    function setMicState(mode, text) {
        ui.micTest.dataset.state = mode;
        ui.micStatus.textContent = text;
    }

    async function micTest() {
        ui.gateError.hidden = true;
        ensureAudio();                        // düğmeye basılan anda (izin penceresinden önce)
        if (stream && micTrack && micTrack.readyState === 'ended') stream = null;   // mikrofon bağlantısı koptuysa yeniden iste
        if (!stream) {
            ui.micBtn.disabled = true;
            ui.micBtn.textContent = 'İzin bekleniyor…';
            try {
                stream = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true } });
            } catch {
                ui.micBtn.disabled = false;
                ui.micBtn.textContent = 'Mikrofona izin ver ve test et';
                setMicState('fail', 'Mikrofona erişilemedi. Adres çubuğundaki izinlerden mikrofona izin verip tekrar dene.');
                return;
            }
            micTrack = stream.getAudioTracks()[0];
            meter(stream, [ui.micLevel, ui.checkLevel]);
            ui.micBtn.hidden = true;
        }
        runVoiceCheck();
    }

    // Aday konuşsun; yeterince ses duyulursa test başarılı ve "Sınava gir" açılır
    function runVoiceCheck() {
        ensureAudio();
        ui.retryBtn.hidden = true;
        ui.startBtn.disabled = true;
        setMicState('listening', 'Şimdi birkaç kelime söyle (örneğin "Hello, my name is ..."). Sesini dinliyoruz…');
        const began = now();
        let voiced = 0, last = now();
        clearInterval(voiceTimer);
        voiceTimer = setInterval(() => {
            const t = now();
            if (micLevelNow >= CFG.voiceLevel) voiced += t - last;
            last = t;
            if (voiced >= CFG.voiceNeededMs) {
                clearInterval(voiceTimer);
                setMicState('ok', 'Mikrofon testi başarılı: sesin geliyor. Sınava girebilirsin.');
                ui.startBtn.disabled = false;
            } else if (t - began >= CFG.voiceTestMs) {
                clearInterval(voiceTimer);
                setMicState('fail', micTrack && micTrack.muted
                    ? 'Mikrofonun başka bir uygulama tarafından kullanılıyor ya da sistemde kapalı. Diğer uygulamaları kapatıp tekrar dene.'
                    : 'Sesin algılanamadı. Mikrofonun açık ve doğru mikrofon seçili mi? Biraz daha yüksek sesle konuşup tekrar dene.');
                ui.retryBtn.hidden = false;
            }
        }, 100);
    }

    // ---------- Bağlantı ----------
    async function start() {
        if (!stream) return;
        ensureAudio();
        unlockClipAudio();
        clearInterval(voiceTimer);
        ui.startBtn.disabled = true;
        ui.gateError.hidden = true;
        ui.startBtn.textContent = 'Bağlanıyor…';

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

            case 'response.done': {
                const u = ev.response && ev.response.usage;
                if (u) {
                    usage.responses++;
                    usage.realtimeInput += u.input_tokens || 0;
                    usage.realtimeOutput += u.output_tokens || 0;
                    const inD = u.input_token_details || {}, outD = u.output_token_details || {};
                    usage.realtimeCachedInput += inD.cached_tokens || 0;
                    usage.realtimeAudioInput += inD.audio_tokens || 0;
                    usage.realtimeAudioOutput += outD.audio_tokens || 0;
                }
                break;
            }

            case 'output_audio_buffer.stopped':
            case 'output_audio_buffer.cleared':   // ses yarıda kesildiyse de "bitti" say
                if (state === 'examiner') examinerFinished();
                break;

            case 'input_audio_buffer.speech_started':
                noteAudioClock(ev.audio_start_ms);
                if (typeof ev.audio_start_ms === 'number') speechStartMs = ev.audio_start_ms;
                candidateSpeaking = true;
                clearTimeout(advanceTimer);
                if (state === 'answering' && !answerStartedAt) answerStartedAt = now();
                if (state === 'talk' && !talkSpeechAt) talkSpeechAt = now();
                break;

            case 'input_audio_buffer.speech_stopped':
                candidateSpeaking = false;
                lastSilenceAt = vadSilenceAt = speechEndedAt(ev.audio_end_ms);
                noteAudioClock(ev.audio_end_ms);
                lastUtteranceMs = typeof ev.audio_end_ms === 'number' ? ev.audio_end_ms - speechStartMs : 0;
                // Mikrofonda son sesin duyulduğu an daha kesin: algılama "sustu"yu ~2–3 sn geç bildirir
                // (+250 ms: seviye 250 ms'de bir okunur, cümle sonundaki kısık ses de konuşmaya dahil)
                if (state === 'answering' && lastLoudAt && lastLoudAt + 250 < lastSilenceAt && lastSilenceAt - lastLoudAt < 4000)
                    lastSilenceAt = lastLoudAt + 250;
                if (state === 'answering') scheduleAdvance();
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
                if (ev.usage) {
                    usage.transcriptionInput += ev.usage.input_tokens || 0;
                    usage.transcriptionOutput += ev.usage.output_tokens || 0;
                }
                const entry = items.get(ev.item_id);
                if (entry) {
                    entry.done = true;
                    entry.text = (ev.transcript || '').trim();
                    // Sessizlik ya da gürültüde yazıya dökme modeli bazen kendi talimatını geri yazar; bu cevap değildir
                    if (PROMPT_ECHO_RE.test(entry.text)) entry.text = '';
                    entry.text = markNonEnglish(entry.text);
                    onCandidateText(entry);
                }
                break;
            }

            case 'conversation.item.input_audio_transcription.failed': {
                const entry = items.get(ev.item_id);
                if (entry) {
                    entry.done = true;
                    // Aday konuştu ama yazıya dökülemedi: cevap kaybolmasın, soru cevapsız sayılmasın
                    if (entry.role === 'candidate' && lastUtteranceMs >= 1500) {
                        entry.text = UNCLEAR;
                        if (state === 'answering') gotAnswer = true;
                    }
                }
                if (state === 'answering' && !candidateSpeaking && gotAnswer) scheduleAdvance();
                break;
            }

            case 'error':
                console.warn('Realtime:', ev.error && ev.error.message);
                break;
        }
    }

    // Olay ne kadar geç gelirse (now - audio_ms) o kadar büyük olur; en küçük değer gerçek farka en yakın olandır.
    // Tahmin hep gerçeğe eşit ya da biraz geç kalır: görevli adayın sözünü hiçbir zaman erken kesmez.
    function noteAudioClock(ms) {
        if (typeof ms !== 'number') return;
        const off = now() - ms;
        if (audioClockOffset === null || off < audioClockOffset) audioClockOffset = off;
    }

    function speechEndedAt(ms) {
        if (typeof ms !== 'number' || audioClockOffset === null) return now();
        return Math.min(now(), Math.max(audioClockOffset + ms, now() - 5000));   // en fazla 5 sn geriye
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

        // Part 2'de üstte hazırlık / konuşma için kalan süre; diğer bölümlerde bölüm süresi
        if (state === 'prep') {
            const left = CFG.part2Prep - secs(prepStartedAt);
            ui.phaseTime.textContent = fmt(left);
            ui.cardTimerValue.textContent = fmt(left);
        } else if (state === 'talk') {
            ui.phaseTime.textContent = '';      // konuşma süresi gösterilmez (gerçek sınavdaki gibi)
        } else {
            ui.phaseTime.textContent = part === 2 ? '' : fmt(secs(partStartedAt));
        }

        trackPauses();
        if (state === 'answering' && micLevelNow >= CFG.pauseLevel) lastLoudAt = now();

        // Yedek: görevlinin "bitti" sinyali gelmezse takılı kalma
        if (state === 'examiner' && secs(examinerSince) > examinerMax) { speakSeq++; stopClip(); examinerFinished(); return; }

        if (state === 'answering') {
            if (answerStartedAt) {
                const elapsed = secs(answerStartedAt);
                ui.answerInfo.hidden = false;
                ui.answerTime.textContent = fmt(elapsed);
                ui.answerInfo.classList.toggle('is-low', current.cap - elapsed <= Math.min(10, current.cap / 3));
                if (elapsed >= current.cap) {
                    send({ type: 'input_audio_buffer.commit' });
                    next(true);
                } else if (lastLoudAt && secs(lastLoudAt) >= stuckLimit()) {
                    // Yedek: konuşma algılama ya da yazıya dökme takıldı ama aday çoktan sustu ("Cevabım bitti" gibi)
                    candidateSpeaking = false;
                    lastSilenceAt = lastLoudAt;     // cevap süresi sessizliği saymasın
                    send({ type: 'input_audio_buffer.commit' });
                    next(false);
                }
            } else if (!candidateSpeaking && secs(listenSince) >= CFG.noAnswerTimeout) {
                next(false);                    // hiç cevap gelmedi
            }
        } else if (state === 'talk') {
            const talked = talkStartedAt ? secs(talkStartedAt) : 0;
            const silence = candidateSpeaking ? 0 : secs(lastSilenceAt);
            if (talked >= CFG.part2Talk) endTalk('time');
            else if (silence >= (talked >= CFG.part2MinTalk ? CFG.part2SilenceEnd : CFG.noAnswerTimeout)) endTalk('silence');
        }
    }

    // Aday konuşmaya başladıktan sonra cevabın ortasındaki uzun sessizlikleri say.
    // Sessizlik ancak aday yeniden konuşursa sayılır (cevap sonundaki sessizlik duraksama değildir).
    function trackPauses() {
        const started = state === 'answering' ? answerStartedAt : state === 'talk' ? talkSpeechAt : 0;
        if (!started) { quietSince = 0; return; }
        if (micLevelNow < CFG.pauseLevel) {
            if (!quietSince) quietSince = now();
        } else {
            if (quietSince && now() - quietSince >= CFG.pauseMin * 1000) pauses++;
            quietSince = 0;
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
        // Yarıda kalan Part 2 konuşmasının süresi de sayılsın
        if (state === 'talk') {
            timing.part2TalkSeconds = Math.round(Math.min(CFG.part2Talk, spokenSeconds(talkStartedAt)));
            timing.part2Pauses = pauses;
        }
        finishing = true;
        state = 'done';
        speakSeq++;
        stopClip();
        clearInterval(tickTimer);
        clearTimeout(prepTimer);
        clearTimeout(advanceTimer);
        setLabel('Sınav bitti');
        ui.phaseTime.textContent = fmt(secs(testStartedAt));
        ui.doneBtn.hidden = true;
        ui.answerInfo.hidden = true;
        ui.cardTimer.hidden = true;
        setExaminer('idle', 'Sınav bitti. Değerlendirme için gönderiliyor…');
        ui.finishBtn.disabled = true;

        await new Promise(r => setTimeout(r, 2000));   // son cevabın yazıya dökülmesini bekle

        try { if (micTrack) micTrack.stop(); } catch { }
        try { if (pc) pc.close(); } catch { }

        $('transcriptJson').value = JSON.stringify(transcript());
        $('durationSeconds').value = String(Math.round(secs(testStartedAt)));
        $('timingJson').value = JSON.stringify(timing);
        window.removeEventListener('beforeunload', warnLeave);
        ui.form.submit();
    }

    function warnLeave(e) {
        if (state !== 'idle' && !finishing) e.preventDefault();
    }

    // ---------- Düğmeler ----------
    ui.micBtn.addEventListener('click', micTest);
    ui.retryBtn.addEventListener('click', micTest);
    ui.startBtn.addEventListener('click', start);
    ui.doneBtn.addEventListener('click', () => {
        if (state === 'answering') { send({ type: 'input_audio_buffer.commit' }); next(false); }
        else if (state === 'talk') endTalk('button');
    });
    ui.finishBtn.addEventListener('click', () => ui.finishDialog.showModal());
    $('cancelFinish').addEventListener('click', () => ui.finishDialog.close());
    $('confirmFinish').addEventListener('click', () => { ui.finishDialog.close(); finish(); });
    window.addEventListener('beforeunload', warnLeave);

    if (!window.RTCPeerConnection || !navigator.mediaDevices) {
        setMicState('fail', "Tarayıcın canlı ses bağlantısını desteklemiyor. Chrome, Edge veya Firefox'un güncel bir sürümünü kullan.");
        ui.micBtn.disabled = true;
    }
})();
