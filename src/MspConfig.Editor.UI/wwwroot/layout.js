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

// Drag the left edge (.col-resize) of the last column to widen it; double-click resets. Works with mouse, pen and touch.
export function watchResize(pane, dotnet, defaultWidth) {
    let start = null;
    const down = e => {
        const h = e.target.closest?.('.col-resize');
        if (!h) return;
        e.preventDefault();
        const col = h.parentElement;
        start = { x: e.clientX, w: col.getBoundingClientRect().width, id: e.pointerId, h };
        h.setPointerCapture(e.pointerId);
    };
    const move = e => {
        if (!start || e.pointerId !== start.id) return;
        dotnet.invokeMethodAsync('SetLastWidth', Math.round(start.w + (start.x - e.clientX)));
    };
    const up = e => { if (start && e.pointerId === start.id) start = null; };
    const dbl = e => { if (e.target.closest?.('.col-resize')) dotnet.invokeMethodAsync('SetLastWidth', defaultWidth); };
    pane.addEventListener('pointerdown', down);
    pane.addEventListener('pointermove', move);
    pane.addEventListener('pointerup', up);
    pane.addEventListener('pointercancel', up);
    pane.addEventListener('dblclick', dbl);
    return { dispose() {
        pane.removeEventListener('pointerdown', down); pane.removeEventListener('pointermove', move);
        pane.removeEventListener('pointerup', up); pane.removeEventListener('pointercancel', up); pane.removeEventListener('dblclick', dbl);
    } };
}
