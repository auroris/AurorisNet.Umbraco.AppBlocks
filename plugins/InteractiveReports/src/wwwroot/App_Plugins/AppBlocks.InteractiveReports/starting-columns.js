// The columns a starting view shows: the last column selection of its active table, or of the table that one is built from
// when it selects none. A report document keeps them in each table's "select" composables.
export function startingColumns(state) {
        const tables = state?.tables ?? {};
        const seen = new Set();
        for (let name = state?.activeTable ?? Object.keys(tables)[0]; name && tables[name] && !seen.has(name); name = tables[name].from) {
                seen.add(name);
                const selection = (tables[name].composables ?? []).filter(c => c?.kind === "select" && Array.isArray(c.columns)).at(-1);
                if (selection) return selection.columns.filter(column => typeof column === "string" && column.length > 0);
        }
        return [];
}
