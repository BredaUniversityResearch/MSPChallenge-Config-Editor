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
