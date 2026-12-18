// Vurgulama ve not alma (Reading, Listening) — gerçek bilgisayarlı IELTS'teki gibi.
// - Metni fareyle ya da parmakla/kalemle seç: küçük bir menü açılır ("Vurgula", "Not ekle").
//   Fareyle seçip sağ tıklamak da aynı menüyü açar.
// - Vurgulu yere tıkla/dokun: notu yaz ya da vurguyu kaldır.
// - Reading'de kısa bir seçimde "Deftere ekle": kelime, o metindeki anlamıyla (sözlükten) ve geçtiği cümleyle
//   kelime defterine kaydedilir. Kelime bir öbeğin parçasıysa ("ask" / "ask for") önce hangisi olduğu sorulur.
// - Vurgular ve notlar cevaplarla birlikte saklanır (sayfa yenilense de, başka cihazdan girilse de kalır).
//
// Nasıl saklanır? Her vurgu, bulunduğu alanın ([data-hl-root]) düz metnindeki başlangıç ve bitiş
// konumuyla kaydedilir. Geri yüklerken aynı konumlar yeniden işaretlenir.
(function () {
    'use strict';

    const ui = window.ExamUI;
    if (!ui) return;

    // Bu öğelerin içindeki yazılar sayılmaz ve işaretlenmez (seçim kutuları, düğmeler vb.)
    const SKIP = 'select, option, button, textarea, input, script, style';

    let marks = [];      // { id, root, start, end, note }
    let nextId = 1;

    // ---------- Metin konumları ----------
    function textNodes(root) {
        const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT, {
            acceptNode: n => n.parentElement && n.parentElement.closest(SKIP)
                ? NodeFilter.FILTER_REJECT
                : NodeFilter.FILTER_ACCEPT
        });
        const list = [];
        while (walker.nextNode()) list.push(walker.currentNode);
        return list;
    }

    // Bir seçim sınırının (düğüm + konum) alanın düz metnindeki karşılığı
    function offsetOf(root, container, offset) {
        const upTo = document.createRange();
        upTo.setStart(root, 0);
        upTo.setEnd(container, offset);
        let total = 0;
        for (const t of textNodes(root)) {
            if (t === container) {
                total += offset;
                break;
            }
            if (upTo.comparePoint(t, t.length) === 0) total += t.length;
            else break;
        }
        return total;
    }

    function rootOf(id) {
        return document.querySelector('[data-hl-root="' + id + '"]');
    }

    // [start, end) aralığını <mark> ile sarar. Sadece yazı düğümleri sarılır; giriş kutuları yerinde kalır.
    function paint(mark) {
        const root = rootOf(mark.root);
        if (!root) return;
        let pos = 0;
        for (const t of textNodes(root)) {
            const len = t.length;
            const s = Math.max(mark.start, pos) - pos;
            const e = Math.min(mark.end, pos + len) - pos;
            pos += len;
            if (s >= e) continue;

            if (e < len) t.splitText(e);
            const target = s > 0 ? t.splitText(s) : t;
            if (!target.data.trim()) continue; // bloklar arasındaki boşlukları sarma

            const el = document.createElement('mark');
            el.className = 'hl' + (mark.note ? ' hl-note' : '');
            el.dataset.hl = String(mark.id);
            if (mark.note) el.title = mark.note;
            target.parentNode.insertBefore(el, target);
            el.appendChild(target);
        }
    }

    function unpaint(mark) {
        for (const el of document.querySelectorAll('mark[data-hl="' + mark.id + '"]')) {
            const parent = el.parentNode;
            while (el.firstChild) parent.insertBefore(el.firstChild, el);
            parent.removeChild(el);
            parent.normalize();
        }
    }

    function refresh(mark) {
        for (const el of document.querySelectorAll('mark[data-hl="' + mark.id + '"]')) {
            el.classList.toggle('hl-note', !!mark.note);
            if (mark.note) el.title = mark.note;
            else el.removeAttribute('title');
        }
    }

    function save() {
        ui.saveDraft();
    }

    // ---------- Seçim menüsü ----------
    const menu = document.createElement('div');
    menu.className = 'hl-menu';
    menu.hidden = true;
    menu.innerHTML =
        '<button type="button" data-act="highlight">Vurgula</button>' +
        '<button type="button" data-act="note">Not ekle</button>' +
        '<button type="button" data-act="vocab">Deftere ekle</button>';
    document.body.appendChild(menu);
    const vocabBtn = menu.querySelector('[data-act="vocab"]');

    // Kısa bildirim (ör. "deftere eklendi")
    const toast = document.createElement('div');
    toast.className = 'hl-toast';
    toast.setAttribute('role', 'status');
    toast.hidden = true;
    document.body.appendChild(toast);
    let toastTimer = 0;
    function showToast(text) {
        toast.textContent = text;
        toast.hidden = false;
        clearTimeout(toastTimer);
        toastTimer = setTimeout(() => { toast.hidden = true; }, 2600);
    }

    let pending = null; // { root, start, end } — menü açıkken seçili aralık

    function currentSelection() {
        const sel = window.getSelection();
        if (!sel || sel.rangeCount === 0 || sel.isCollapsed) return null;
        const range = sel.getRangeAt(0);
        const a = (range.startContainer.nodeType === 1 ? range.startContainer : range.startContainer.parentElement);
        const b = (range.endContainer.nodeType === 1 ? range.endContainer : range.endContainer.parentElement);
        const rootA = a && a.closest('[data-hl-root]');
        const rootB = b && b.closest('[data-hl-root]');
        if (!rootA || rootA !== rootB) return null;

        const start = offsetOf(rootA, range.startContainer, range.startOffset);
        const end = offsetOf(rootA, range.endContainer, range.endOffset);
        if (end - start < 1) return null;
        const text = sel.toString().replace(/\s+/g, ' ').trim();
        return { root: rootA.dataset.hlRoot, start, end, rect: range.getBoundingClientRect(), range: range.cloneRange(), text, block: a };
    }

    // Kelime defteri için: seçimin geçtiği cümle (paragraf etiketi, soru numarası, kutular hariç)
    function contextOf(blockStart, term) {
        const block = blockStart.closest('.passage-para, .q-text, .q-body, .q-box-row, li, p') || blockStart;
        const clone = block.cloneNode(true);
        clone.querySelectorAll('.para-label, .q-num, select, input, button').forEach(n => n.remove());
        const text = clone.textContent.replace(/\s+/g, ' ').trim();
        const sentences = text.match(/[^.!?]+[.!?]*/g) || [text];
        const lower = term.toLowerCase();
        const hit = sentences.find(x => x.toLowerCase().includes(lower)) || text;
        return hit.trim().slice(0, 300);
    }

    const isShortTerm = t => t.length > 0 && t.length <= 60 && t.split(' ').length <= 6 && /\p{L}/u.test(t);

    function placeNear(el, rect, below) {
        el.hidden = false;
        const w = el.offsetWidth, h = el.offsetHeight;
        let left = rect.left + rect.width / 2 - w / 2;
        const vw = document.documentElement.clientWidth || window.innerWidth;
        left = Math.max(8, Math.min(left, vw - w - 8));
        let top = below ? rect.bottom + 10 : rect.top - h - 10;
        if (top < 8) top = rect.bottom + 10;
        if (top + h > window.innerHeight - 8) top = Math.max(8, rect.top - h - 10);
        top = Math.max(8, Math.min(top, window.innerHeight - h - 8)); // seçim ekran dışına kaydıysa da görünür kalsın
        el.style.left = left + 'px';
        el.style.top = top + 'px';
    }

    // Son kullanılan işaretçi: fare mi, parmak/kalem mi? (dokunmatik dizüstülerde ikisi de olabilir)
    let lastPointer = window.matchMedia('(pointer: coarse)').matches ? 'touch' : 'mouse';
    document.addEventListener('pointerdown', e => {
        if (!menu.contains(e.target) && !pop.contains(e.target)) lastPointer = e.pointerType || 'mouse';
    }, true);
    const touchLike = () => lastPointer !== 'mouse';

    function showMenu() {
        const s = currentSelection();
        if (!s) {
            hideMenu();
            return;
        }
        pending = s;
        vocabBtn.hidden = !vocabUrl || !isShortTerm(s.text);
        // Dokunmatik ekranda telefonun kendi menüsü seçimin üstünde çıkar; bizimki altta dursun
        placeNear(menu, s.rect, touchLike());
    }

    // ---------- Kelime defterine ekleme ----------
    const examForm = document.getElementById('examForm');
    const vocabUrl = examForm?.dataset.vocabUrl;
    const tokenInput = examForm?.querySelector('input[name="__RequestVerificationToken"]');

    // Kelime bir öbeğin parçasıysa seçenekler: "ask — sormak" / "ask for — istemek"
    const chooser = document.createElement('div');
    chooser.className = 'hl-menu hl-choose';
    chooser.hidden = true;
    document.body.appendChild(chooser);
    chooser.addEventListener('pointerdown', e => e.preventDefault());

    async function addToVocabulary(sel, term, exact) {
        const part = (/-(\d+)$/.exec(sel.root) || [])[1] || '';
        const body = new URLSearchParams({
            term: term || sel.text, context: sel.context || contextOf(sel.block, sel.text),
            attemptId: String(ui.attemptId), part, exact: exact ? 'true' : 'false'
        });
        if (tokenInput) body.append('__RequestVerificationToken', tokenInput.value);
        try {
            const res = await fetch(vocabUrl, { method: 'POST', body, credentials: 'same-origin' });
            const data = res.ok ? await res.json() : null;
            if (data?.choose) {
                showChoices({ ...sel, context: body.get('context') }, data.choose);
                return;
            }
            showToast(data?.message || 'Deftere eklenemedi. Tekrar dene.');
        } catch {
            showToast('Bağlantı yok; kelime deftere eklenemedi.');
        }
    }

    function showChoices(sel, options) {
        chooser.replaceChildren();
        const title = document.createElement('p');
        title.className = 'hl-choose-title';
        title.textContent = 'Hangisini ekleyelim?';
        chooser.appendChild(title);
        for (const o of options) {
            const b = document.createElement('button');
            b.type = 'button';
            const t = document.createElement('strong');
            t.textContent = o.term;
            b.append(t, ' — ' + o.meaning);
            b.addEventListener('click', () => {
                chooser.hidden = true;
                addToVocabulary(sel, o.term, true);
            });
            chooser.appendChild(b);
        }
        // Cevap gelene kadar sayfa kaymış olabilir: konumu seçimin şimdiki yerinden hesapla
        placeNear(chooser, sel.range ? sel.range.getBoundingClientRect() : sel.rect, touchLike());
    }

    document.addEventListener('pointerdown', e => {
        if (!chooser.hidden && !chooser.contains(e.target)) chooser.hidden = true;
    });

    function hideMenu() {
        menu.hidden = true;
        pending = null;
    }

    // Menüye basınca seçim kaybolmasın
    menu.addEventListener('pointerdown', e => e.preventDefault());
    menu.addEventListener('mousedown', e => e.preventDefault());

    menu.addEventListener('click', e => {
        const act = e.target.closest('button')?.dataset.act;
        if (!act || !pending) return;
        if (act === 'vocab') {
            const sel = pending;
            window.getSelection().removeAllRanges();
            hideMenu();
            addToVocabulary(sel);
            return;
        }
        const mark = { id: nextId++, root: pending.root, start: pending.start, end: pending.end, note: '' };
        marks.push(mark);
        paint(mark);
        window.getSelection().removeAllRanges();
        hideMenu();
        save();
        if (act === 'note') openNote(mark);
    });

    let selTimer = 0;
    document.addEventListener('selectionchange', () => {
        clearTimeout(selTimer);
        // Seçim bitene kadar bekle (parmakla seçerken tutamaçlar sürüklenir)
        // Parmak/kalemle seçimde "mouseup" gelmeyebilir; menüyü seçim durunca aç
        const touch = touchLike();
        selTimer = setTimeout(() => {
            const sel = window.getSelection();
            if (!sel || sel.isCollapsed) hideMenu();
            else if (touch) showMenu();
        }, touch ? 450 : 50);
    });

    document.addEventListener('mouseup', e => {
        if (menu.contains(e.target) || pop.contains(e.target)) return;
        setTimeout(showMenu, 0);
    });

    // Sağ tık: seçim varsa tarayıcı menüsü yerine bizim menü (gerçek sınavdaki gibi)
    document.addEventListener('contextmenu', e => {
        if (!e.target.closest('[data-hl-root]')) return;
        const s = currentSelection();
        if (!s) return;
        e.preventDefault();
        pending = s;
        vocabBtn.hidden = !vocabUrl || !isShortTerm(s.text);
        placeNear(menu, s.rect, false);
    });

    // ---------- Not penceresi ----------
    const pop = document.createElement('div');
    pop.className = 'hl-pop';
    pop.hidden = true;
    pop.innerHTML =
        '<label class="hl-pop-label" for="hlNote">Not</label>' +
        '<textarea id="hlNote" rows="3" placeholder="Bu kısımla ilgili notun..."></textarea>' +
        '<div class="hl-pop-actions">' +
        '<button type="button" data-act="remove" class="hl-pop-remove">Vurguyu kaldır</button>' +
        '<button type="button" data-act="close" class="hl-pop-close">Kaydet</button>' +
        '</div>';
    document.body.appendChild(pop);
    const noteInput = pop.querySelector('textarea');
    let openMark = null;

    function openNote(mark) {
        const el = document.querySelector('mark[data-hl="' + mark.id + '"]');
        if (!el) return;
        openMark = mark;
        noteInput.value = mark.note || '';
        placeNear(pop, el.getBoundingClientRect(), true);
        noteInput.focus({ preventScroll: true });
    }

    function closeNote() {
        if (!openMark) return;
        const note = noteInput.value.trim().slice(0, 1000);
        if (note !== openMark.note) {
            openMark.note = note;
            refresh(openMark);
            save();
        }
        openMark = null;
        pop.hidden = true;
    }

    pop.addEventListener('click', e => {
        const act = e.target.closest('button')?.dataset.act;
        if (act === 'close') closeNote();
        if (act === 'remove' && openMark) {
            const m = openMark;
            openMark = null;
            pop.hidden = true;
            unpaint(m);
            marks = marks.filter(x => x !== m);
            save();
            // Kalan vurgular aynı düğümleri paylaşmış olabilir: alanı yeniden çiz
            repaintRoot(m.root);
        }
    });

    noteInput.addEventListener('keydown', e => {
        if (e.key === 'Escape') closeNote();
    });

    // Vurgulu yere tıklayınca not penceresi (bir şey seçilmiyorsa)
    document.addEventListener('click', e => {
        if (pop.contains(e.target) || menu.contains(e.target)) return;
        const el = e.target.closest('mark[data-hl]');
        const sel = window.getSelection();
        if (el && (!sel || sel.isCollapsed)) {
            const mark = marks.find(m => String(m.id) === el.dataset.hl);
            if (mark) {
                if (openMark && openMark !== mark) closeNote();
                openNote(mark);
                return;
            }
        }
        if (openMark && !e.target.closest('.hl-pop')) closeNote();
    });

    // Panel kayınca menü ve not penceresi yanlış yerde kalmasın
    document.addEventListener('scroll', e => {
        if (pop.contains(e.target)) return; // not kutusunun kendi kayması
        hideMenu();
        if (openMark) closeNote();
    }, true);

    function repaintRoot(rootId) {
        const inRoot = marks.filter(m => m.root === rootId);
        for (const m of inRoot) unpaint(m);
        for (const m of inRoot) paint(m);
    }

    // ---------- Saklama ----------
    ui.setMarksProvider(() => marks.map(m => ({ id: m.id, root: m.root, start: m.start, end: m.end, note: m.note })));

    for (const m of ui.restoredMarks || []) {
        if (typeof m.start !== 'number' || typeof m.end !== 'number' || !m.root) continue;
        const mark = { id: nextId++, root: String(m.root), start: m.start, end: m.end, note: String(m.note || '') };
        marks.push(mark);
        paint(mark);
    }
})();
