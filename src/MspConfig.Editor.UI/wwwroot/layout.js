// Reports the width of an element to a .NET object whenever it changes (used to fold columns that do not fit).
export function watchWidth(el, dotnet) {
    const report = () => dotnet.invokeMethodAsync('SetWidth', Math.round(el.clientWidth));
    const ro = new ResizeObserver(report);
    ro.observe(el);
    report();
    return { dispose() { ro.disconnect(); } };
}

// Asks the browser to confirm closing the page while there are unsaved changes.
const warn = e => { e.preventDefault(); e.returnValue = ''; };
export function setDirty(flag) {
    window.removeEventListener('beforeunload', warn);
    if (flag) window.addEventListener('beforeunload', warn);
}

// Drag and drop of list items. The rows carry data-list and data-idx; the marker is set on the DOM here (no re-render while
// dragging, so it does not flicker) and the move is reported to .NET on drop.
let dropReady = false;
export function enableListDrop(dotnet) {
    if (dropReady) return;
    dropReady = true;
    let src = null, mark = null;
    const rowOf = e => (e.target instanceof Element ? e.target.closest('.row[data-list]') : null);
    const clear = () => { if (mark) { mark.classList.remove('drop-top', 'drop-bottom'); mark = null; } };
    const valid = r => src && r && r.dataset.list === src.list && Number(r.dataset.idx) !== src.idx;
    document.addEventListener('dragstart', e => {
        const r = rowOf(e);
        src = r ? { list: r.dataset.list, idx: Number(r.dataset.idx) } : null;
        if (src) { e.dataTransfer.effectAllowed = 'move'; e.dataTransfer.setData('text/plain', ''); }
    });
    document.addEventListener('dragover', e => {
        const r = rowOf(e);
        if (!valid(r)) { clear(); return; }
        e.preventDefault();
        e.dataTransfer.dropEffect = 'move';
        if (mark !== r) { clear(); mark = r; }
        r.classList.add(Number(r.dataset.idx) < src.idx ? 'drop-top' : 'drop-bottom');
    });
    document.addEventListener('drop', e => {
        const r = rowOf(e);
        if (!valid(r)) return;
        e.preventDefault();
        const list = src.list, from = src.idx, to = Number(r.dataset.idx);
        clear();
        src = null;
        dotnet.invokeMethodAsync('DropItem', list, from, to);
    });
    document.addEventListener('dragend', () => { clear(); src = null; });
}

// Tells .NET when the page gets the focus again (tab switch or window focus), at most once per half second.
let focusReady = false;
export function watchFocus(dotnet) {
    if (focusReady) return;
    focusReady = true;
    let timer = 0;
    const report = () => {
        clearTimeout(timer);
        timer = setTimeout(() => dotnet.invokeMethodAsync('TabFocused'), 500);
    };
    window.addEventListener('focus', report);
    document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'visible') report(); });
}
