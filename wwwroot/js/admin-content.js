// Yönetim > Testler: onay soruları ve adresteki yerin açılması
(() => {
    document.querySelectorAll('form[data-confirm]').forEach(form => {
        form.addEventListener('submit', e => { if (!confirm(form.dataset.confirm)) e.preventDefault(); });
    });

    // Cevap anahtarı değiştiyse kaydetmeden önce sorulur: yükselen puanlar geri alınamaz
    document.querySelectorAll('form[data-fix]').forEach(form => {
        const answer = form.querySelector('[data-answer]');
        if (!answer) return;
        const read = () => [...answer.querySelectorAll('input, select, textarea')]
            .map(x => x.type === 'checkbox' ? x.checked : x.value.trim()).join('\n');
        const before = read();
        form.addEventListener('submit', e => {
            if (read() !== before && !confirm('Cevap anahtarı değişecek. Eski denemeler yeni anahtarla puanlanır; yükselen puanlar sonradan geri alınamaz. Kaydedilsin mi?'))
                e.preventDefault();
        });
    });

    // "#q12" ile gelindiyse o soru açılır
    function openTarget() {
        const item = location.hash.length > 1 && document.getElementById(decodeURIComponent(location.hash.slice(1)));
        if (!item || !item.matches('details')) return;
        item.closest('[data-holder]')?.setAttribute('open', '');
        item.open = true;
        item.scrollIntoView({ block: 'start' });
    }
    addEventListener('hashchange', openTarget);
    openTarget();
})();
