// Gece / gündüz modu. Tercih tarayıcıda saklanır, site ve sınav ekranı aynı ayarı kullanır.
// Sayfa ilk açılırken tema <head> içindeki küçük script ile uygulanır (beyaz yanıp sönmesin diye);
// bu dosya sadece düğmeyi yönetir.
(function () {
    'use strict';

    const root = document.documentElement;

    function isDark() {
        return root.dataset.theme === 'dark';
    }

    function apply(dark) {
        if (dark) root.dataset.theme = 'dark';
        else delete root.dataset.theme;

        try { localStorage.setItem('site-theme', dark ? 'dark' : 'light'); } catch { /* gizli sekme vs. */ }

        for (const btn of document.querySelectorAll('[data-theme-toggle]')) {
            btn.setAttribute('aria-label', dark ? 'Gündüz moduna geç' : 'Gece moduna geç');
            btn.setAttribute('aria-pressed', String(dark));
        }
    }

    for (const btn of document.querySelectorAll('[data-theme-toggle]')) {
        btn.addEventListener('click', () => apply(!isDark()));
    }

    apply(isDark());
})();

// Hesap menüsü: dışarı tıklayınca ya da Esc'e basınca kapansın
document.addEventListener('click', function (e) {
    document.querySelectorAll('.nav-account[open]').forEach(function (d) {
        if (!d.contains(e.target)) d.removeAttribute('open');
    });
});
document.addEventListener('keydown', function (e) {
    if (e.key === 'Escape') document.querySelectorAll('.nav-account[open]').forEach(function (d) { d.removeAttribute('open'); });
});
