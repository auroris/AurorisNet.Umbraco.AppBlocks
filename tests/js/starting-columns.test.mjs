import test from 'node:test';
import assert from 'node:assert/strict';
import { startingColumns } from '../../components/InteractiveReportsFormComponent/src/wwwroot/App_Plugins/AppBlocks.InteractiveReports/starting-columns.js';

test('the active table shows its last selected columns or inherits its source selection', () => {
    const tables = {
        base: { composables: [{ kind: 'select', columns: ['ID'] }] },
        rows: { from: 'base', composables: [{ kind: 'select', columns: ['OLD'] }, { kind: 'sort' }, { kind: 'select', columns: ['NAME', 'PHONE'] }] },
        filtered: { from: 'base', composables: [{ kind: 'filter' }] },
    };
    assert.deepEqual(startingColumns({ tables, activeTable: 'rows' }), ['NAME', 'PHONE']);
    assert.deepEqual(startingColumns({ tables, activeTable: 'filtered' }), ['ID']);
    assert.deepEqual(startingColumns({ tables }), ['ID']);
    assert.deepEqual(startingColumns(null), []);
    assert.deepEqual(startingColumns({ tables: { a: { from: 'a' } } }), []);
});
