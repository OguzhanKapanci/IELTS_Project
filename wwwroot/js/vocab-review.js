// Kelime tekrar kartları.
// - Yeni kelime (hiç tekrar edilmemiş): anlamıyla birlikte gösterilir, tek düğme "Öğrendim, sonra sor".
//   Deftere eklenen kelimeyi kullanıcı zaten bilmiyor; ilk görüşte "biliyor muydun?" diye sormak anlamsız.
// - Daha önce öğrenilen kelime: önce anlam gizli -> "Anlamı göster" -> "Hatırladım" / "Hatırlayamadım".
//   Hatırlanamayan kelime aynı oturumda tekrar gösterilmez; ertesi gün yeniden sorulur.
// Her sonuç arka planda sunucuya kaydedilir (aralıklı tekrar), kart beklemeden ilerler.
(function () {
    'use strict';

    const root = document.getElementById('review');
    if (!root) return;

    const url = root.dataset.answerUrl;
    const token = document.querySelector('#reviewToken input[name="__RequestVerificationToken"]')?.value;
    const cards = Array.from(root.querySelectorAll('.vc-card'));
    const btn = {
        learn: document.getElementById('vcLearn'),
        show: document.getElementById('vcShow'),
        no: document.getElementById('vcNo'),
        yes: document.getElementById('vcYes')
    };
    const countEl = document.getElementById('vcCount');
    const hintEl = document.getElementById('vcHint');

    let index = -1;
    let current = null;
    let mode = null;           // 'learn' | 'ask' | 'answer'
    const stats = { learned: 0, knew: 0, forgot: 0 };

    function setButtons(visible) {
        for (const [name, el] of Object.entries(btn)) el.hidden = !visible.includes(name);
    }

    function next() {
        if (current) current.hidden = true;
        index++;
        current = cards[index] || null;
        if (!current) return finish();

        current.hidden = false;
        countEl.textContent = String(index + 1);
        const back = current.querySelector('.vc-back');

        if (current.dataset.new === 'true') {
            mode = 'learn';
            back.hidden = false;
            setButtons(['learn']);
            hintEl.textContent = 'Yarın bu kelimeyi sana soracağız.';
        } else {
            mode = 'ask';
            back.hidden = true;
            setButtons(['show']);
            hintEl.textContent = 'Önce anlamını kendin hatırlamaya çalış.';
        }
        document.activeElement?.blur();
    }

    function reveal() {
        if (mode !== 'ask') return;
        mode = 'answer';
        current.querySelector('.vc-back').hidden = false;
        setButtons(['no', 'yes']);
        hintEl.textContent = 'Hatırladığın kelimeler daha seyrek, hatırlayamadıkların yarın tekrar sorulur.';
        // Odak bir cevap düğmesinde kalırsa boşluk tuşu yanlışlıkla cevap verir; odağı bırak
        document.activeElement?.blur();
    }

    function send(result) {
        const body = new URLSearchParams({ id: current.dataset.id, result });
        if (token) body.append('__RequestVerificationToken', token);
        fetch(url, { method: 'POST', body, credentials: 'same-origin', keepalive: true })
            .catch(() => { /* bağlantı yoksa bu sonuç kaydedilmez; kelime sonraki tekrarda yine gelir */ });
        stats[result]++;
        next();
    }

    function finish() {
        root.hidden = true;
        document.getElementById('vcDone').hidden = false;
        const parts = [];
        if (stats.learned) parts.push(stats.learned + ' yeni kelime öğrendin');
        if (stats.knew) parts.push(stats.knew + ' kelimeyi hatırladın');
        if (stats.forgot) parts.push(stats.forgot + ' kelime yarın tekrar sorulacak');
        document.getElementById('vcSummary').textContent =
            (parts.length ? parts.join(', ') + '. ' : '') +
            'Hatırladığın kelimeler birkaç gün sonra yeniden karşına çıkacak.';
    }

    btn.learn.addEventListener('click', () => mode === 'learn' && send('learned'));
    btn.show.addEventListener('click', reveal);
    btn.no.addEventListener('click', () => mode === 'answer' && send('forgot'));
    btn.yes.addEventListener('click', () => mode === 'answer' && send('knew'));

    document.addEventListener('keydown', e => {
        if (e.target instanceof Element && e.target.closest('input, textarea')) return;
        if (e.key === ' ' || e.key === 'Enter') {
            e.preventDefault();
            if (mode === 'learn') send('learned');
            else if (mode === 'ask') reveal();
        } else if (mode === 'answer' && e.key === '1') {
            send('forgot');
        } else if (mode === 'answer' && e.key === '2') {
            send('knew');
        }
    });

    next();
})();
