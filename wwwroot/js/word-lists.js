// Kelime listesi sayfaları (IELTS/Oxford listeleri, Speaking konusu):
//  - arama kutusu: yazdıkça kelimeyi, Türkçesini ya da eş anlamlısını içeren satırlar kalır
//  - yıldız: kelimeyi favorilere ekler ya da çıkarır (Favoriler sekmesinde toplanır)
//  - hoparlör düğmesi: kelimeyi tarayıcının kendi sesiyle İngilizce okur (ücretsiz, internet gerekmez)
(function () {
    'use strict';

    const list = document.getElementById('wlList');
    if (!list) return;

    const rows = Array.from(list.querySelectorAll('.wl-row'));
    const search = document.getElementById('wlSearch');
    const none = document.getElementById('wlNone');
    const toast = document.getElementById('wlToast');
    const token = document.querySelector('#wlToken input[name="__RequestVerificationToken"]')?.value;

    // Arama
    search?.addEventListener('input', () => {
        const q = search.value.trim().toLocaleLowerCase('tr');
        let shown = 0;
        for (const r of rows) {
            const hit = !q || r.dataset.search.toLocaleLowerCase('tr').includes(q);
            r.hidden = !hit;
            if (hit) shown++;
        }
        if (none) none.hidden = shown > 0;
    });

    let toastTimer = 0;
    function say(text) {
        if (!toast) return;
        toast.textContent = text;
        toast.classList.add('is-on');
        clearTimeout(toastTimer);
        toastTimer = setTimeout(() => toast.classList.remove('is-on'), 2600);
    }

    const onFavoritesPage = list.dataset.favoritesPage === 'true';
    const favCount = document.getElementById('favCount');

    function setFav(btn, on) {
        btn.classList.toggle('is-on', on);
        btn.setAttribute('aria-pressed', on ? 'true' : 'false');
        btn.title = on ? 'Favorilerden çıkar' : 'Favorilere ekle';
    }

    // Favori yıldızı: önce görünüşü değiştir, sunucu cevabı gelince doğrula
    list.addEventListener('click', async e => {
        const fav = e.target.closest('.wl-fav');
        if (fav) {
            if (fav.disabled) return;
            fav.disabled = true;
            const wasOn = fav.classList.contains('is-on');
            setFav(fav, !wasOn);
            fav.classList.add('is-pop');
            setTimeout(() => fav.classList.remove('is-pop'), 160);
            try {
                const body = new URLSearchParams({ id: fav.dataset.id });
                if (token) body.append('__RequestVerificationToken', token);
                const res = await fetch(list.dataset.favUrl, { method: 'POST', body });
                if (!res.ok) throw new Error(res.status);
                const r = await res.json();
                setFav(fav, r.favorite);
                say(r.favorite ? 'Favorilere eklendi.' : 'Favorilerden çıkarıldı.');

                // Favoriler sayfasında yıldızı kaldırılan kelime listeden çıkar
                if (onFavoritesPage && !r.favorite) {
                    const row = fav.closest('.wl-row');
                    rows.splice(rows.indexOf(row), 1);
                    row.remove();
                    if (favCount) favCount.textContent = rows.length;
                    if (rows.length === 0) location.reload();
                }
            } catch (err) {
                setFav(fav, wasOn);
                say('Kaydedilemedi. Bağlantını kontrol edip tekrar dene.');
            }
            fav.disabled = false;
            return;
        }

        // Telaffuz
        const sayBtn = e.target.closest('.wl-say');
        if (sayBtn && 'speechSynthesis' in window) {
            const u = new SpeechSynthesisUtterance(sayBtn.dataset.say);
            u.lang = 'en-GB';
            u.rate = 0.9;
            const voice = speechSynthesis.getVoices().find(v => v.lang === 'en-GB') || speechSynthesis.getVoices().find(v => v.lang.startsWith('en'));
            if (voice) u.voice = voice;
            speechSynthesis.cancel();
            speechSynthesis.speak(u);
        }
    });

    // Tarayıcı konuşamıyorsa hoparlör düğmelerini gizle
    if (!('speechSynthesis' in window)) {
        list.querySelectorAll('.wl-say').forEach(b => b.hidden = true);
    }
})();
