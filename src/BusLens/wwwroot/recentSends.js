// BusLens: last 5 sends per target, kept in this browser only (localStorage). Our code, no dependencies.
const key = entity => `buslens:recent:${entity}`;

export function load(entity) {
    try { return JSON.parse(localStorage.getItem(key(entity)) || "[]"); }
    catch { return []; }
}

export function save(entity, item) {
    try {
        const items = load(entity).filter(x => x.body !== item.body);
        items.unshift(item);
        localStorage.setItem(key(entity), JSON.stringify(items.slice(0, 5)));
    } catch { /* storage full or disabled: recent sends are a convenience only */ }
}
