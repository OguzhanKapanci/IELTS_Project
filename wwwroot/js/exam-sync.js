// Kaldığı yerden devam (Reading, Listening, Writing ortak):
// - Cevap taslağını hem bu tarayıcıda (localStorage) hem sunucuda saklar. Başka cihazdan girilse de cevaplar gelir.
// - Sayfada geçen süreyi sunucuya bildirir. Süre sadece sayfa açıkken işler; sayfa kapalıyken durur.
// - Bağlantı koparsa üstte uyarı gösterir, cevaplar tarayıcıda kalır, bağlantı gelince sunucuya gönderilir.
// - Süre bağlantı yokken dolarsa cevaplar bağlantı gelince otomatik gönderilir.
window.ExamSync = function (form, options) {
    'use strict';

    const PUSH_EVERY_MS = 15000;   // en az bu sıklıkla sunucuya kayıt (süre bildirimi için)
    const PUSH_AFTER_EDIT_MS = 3000;

    const storageKey = options.storageKey;
    const saveUrl = form.dataset.saveUrl;
    const tokenInput = form.querySelector('input[name="__RequestVerificationToken"]');

    let lastAck = performance.now();   // sunucunun en son süre bildirimini aldığı an
    let dirty = false;                 // sunucuya gönderilmemiş değişiklik var mı
    let latest = null;                 // en güncel taslak (JSON); sunucuya hep bu gönderilir
    let storedHere = true;             // son taslak bu tarayıcıya da yazılabildi mi (depolama dolu ya da kapalı olabilir)
    let inFlight = false;
    let stopped = false;
    let editTimer = 0;

    // ---------- Bağlantı uyarısı ----------
    const banner = document.createElement('div');
    banner.className = 'exam-offline';
    banner.setAttribute('role', 'status');
    banner.hidden = true;
    document.body.appendChild(banner);

    // cause: ne oldu, next: ne olacak / ne yapmalı.
    // Tarayıcıya yazılamadıysa cevaplar yalnızca açık sayfadadır: "saklanıyor" denmez, sayfanın kapatılmaması istenir.
    function setOffline(cause = 'Bağlantı yok.', next = 'bağlantı gelince kaydedilecek.') {
        const where = storedHere ? 'Cevapların bu cihazda saklanıyor; ' : 'Cevapların yalnızca bu sayfada duruyor, sayfayı kapatma ve yenileme; ';
        banner.textContent = cause + ' ' + where + next;
        banner.hidden = false;
    }

    function setOnline() {
        banner.hidden = true;
    }

    // ---------- Taslak ----------
    function parse(json) {
        if (!json) return null;
        try { return JSON.parse(json); } catch { return null; }
    }

    function readLocal() {
        try { return parse(localStorage.getItem(storageKey)); } catch { return null; } // depolama kapalı
    }

    // Tarayıcıdaki ve sunucudaki taslaktan daha yeni olanı
    function load() {
        const local = readLocal();
        const server = parse(form.dataset.draft);
        if (!server) return local;
        if (!local) return server;
        return (server.savedAt || 0) > (local.savedAt || 0) ? server : local;
    }

    // Taslağı tarayıcıya yaz ve kısa süre sonra sunucuya gönder
    function save() {
        const draft = options.getDraft();
        draft.savedAt = Date.now();
        latest = JSON.stringify(draft);
        try {
            localStorage.setItem(storageKey, latest);
            storedHere = true;
        } catch {
            storedHere = false; // depolama dolu/kapalı: tarayıcıda eski taslak kalmış olabilir, sunucuya yine de güncel olan gider
        }
        dirty = true;
        clearTimeout(editTimer);
        editTimer = setTimeout(push, PUSH_AFTER_EDIT_MS);
    }

    function elapsedSeconds() {
        return Math.max(0, Math.floor((performance.now() - lastAck) / 1000));
    }

    function buildBody() {
        const elapsed = elapsedSeconds();
        const body = new FormData();
        if (tokenInput) body.append('__RequestVerificationToken', tokenInput.value);
        body.append('elapsed', String(elapsed));
        const sendDraft = dirty;
        if (sendDraft) body.append('draft', latest);
        return { body, elapsed, sendDraft };
    }

    async function push() {
        if (stopped || inFlight || !saveUrl) return;
        inFlight = true;
        const { body, elapsed, sendDraft } = buildBody();
        if (sendDraft) dirty = false;

        try {
            const res = await fetch(saveUrl, { method: 'POST', body, credentials: 'same-origin' });
            const isJson = (res.headers.get('content-type') || '').includes('application/json');
            if (res.ok && isJson) {
                lastAck += elapsed * 1000; // bildirilen süre kadar ilerlet (küsurat kaybolmasın)
                setOnline();
            } else if (res.status === 409) {
                stopped = true; // deneme başka bir sekmede gönderilmiş ya da bırakılmış
            } else {
                if (sendDraft) dirty = true;
                if (!isJson && res.ok) setOffline('Oturumun kapanmış olabilir.', storedHere ? 'tekrar giriş yapıp teste dönebilirsin.' : 'başka bir sekmede tekrar giriş yap.');
            }
        } catch {
            if (sendDraft) dirty = true;
            setOffline();
        } finally {
            inFlight = false;
        }
    }

    setInterval(push, PUSH_EVERY_MS);
    window.addEventListener('online', push);
    window.addEventListener('offline', () => setOffline());
    if (!navigator.onLine) setOffline();

    // Sayfa kapanırken son durumu gönder (cevap yetişmeyebilir; tarayıcıdaki kopya zaten duruyor)
    window.addEventListener('pagehide', () => {
        if (stopped || !saveUrl || !navigator.sendBeacon) return;
        try { navigator.sendBeacon(saveUrl, buildBody().body); } catch { /* yoksay */ }
    });

    // ---------- Gönderme ----------
    function addElapsedField() {
        let input = form.querySelector('input[name="elapsed"]');
        if (!input) {
            input = document.createElement('input');
            input.type = 'hidden';
            input.name = 'elapsed';
            form.appendChild(input);
        }
        input.value = String(elapsedSeconds());
    }

    // Kullanıcı "Gönder"e bastığında (form submit olayı). Bağlantı yoksa gönderimi durdurur.
    function beforeSubmit(e) {
        if (!navigator.onLine) {
            e.preventDefault();
            setOffline('Bağlantı yok, cevapların gönderilemedi.', 'bağlantı gelince tekrar "Gönder"e bas.');
            return false;
        }
        stopped = true;
        addElapsedField();
        return true;
    }

    // Süre dolduğunda: onay sormadan gönder, bağlantı yoksa bağlantı gelince gönder
    function submitWhenOnline() {
        stopped = true;
        const go = () => {
            addElapsedField();
            form.submit();
        };
        if (navigator.onLine) {
            go();
            return;
        }
        setOffline('Süre doldu, bağlantı yok.', 'bağlantı gelince otomatik gönderilecek.');
        window.addEventListener('online', go, { once: true });
    }

    return { load, save, beforeSubmit, submitWhenOnline };
};
