// The engine receives JSON, never a reference to a host model or service.
(function (documentJson, viewJson, writable, limit, run) {
    'use strict';
    const document = JSON.parse(documentJson), view = JSON.parse(viewJson);
    const operations = [], byId = new Map(), metrics = new Map();
    for (const box of view?.elements ?? []) metrics.set(box.id, box);
    let sequence = 0;
    const alias = () => '$' + (++sequence);
    const qualify = type => type.includes(':') ? type : 'desuwa.core:' + type;
    const copy = value => JSON.parse(JSON.stringify(value, (_, item) => {
        if (typeof item === 'number' && !Number.isFinite(item)) throw new Error('Non-finite number');
        return item;
    }));
    function emit(op) {
        if (!writable) throw new Error('Read-only script. Use script.execute to edit.');
        if (operations.length >= limit) throw new Error(`Exceeded ${limit} operations`);
        operations.push(copy(op));
    }
    function node(record, siblings) {
        const target = record.id;
        const state = record.state ??= {};
        const handle = {
            id: target, type: record.type,
            get name() { return record.name; },
            get enabled() { return record.isEnabled !== false; },
            get fields() { return copy(state); },
            get(key) { return Object.hasOwn(state, key) ? copy(state[key]) : undefined; },
            set(key, value) {
                if (typeof key === 'object') {
                    for (const [k, v] of Object.entries(key)) this.set(k, v);
                } else {
                    emit({op:'setField', target, field:key, value});
                    state[key] = copy(value);
                }
                return this;
            },
            owned(key) {
                // A new handle has no serialized defaults yet. The native patch
                // resolves and validates the fixed child against the registration.
                const id = target + '/' + key;
                if (byId.has(id)) return byId.get(id);
                const child = state[key];
                if (Array.isArray(child) || child != null && typeof child !== 'object')
                    throw new Error(`Not a fixed child: ${key}`);
                return node({...child, id});
            },
            drive(field, drivers) { emit({op:'setDriverStack', target, field, drivers}); return this; },
            expose(field, name, group = '') { emit({op:'expose', target, field, name, group}); return this; },
            enable(value) { emit({op:'setEnabled', target, value}); record.isEnabled = value; return this; },
            rename(name) { emit({op:'rename', target, name}); record.name = name; return this; },
            move(index) {
                if (!siblings || !Number.isInteger(index) || index < 0 || index >= siblings.length) throw new Error('Invalid index');
                emit({op:'move', target, index});
                siblings.splice(siblings.indexOf(this), 1); siblings.splice(index, 0, this); return this;
            },
            remove() {
                if (!siblings || !siblings.includes(this)) throw new Error('Cannot remove this node');
                emit({op:'remove', target});
                siblings.splice(siblings.indexOf(this), 1);
                const forget = n => { byId.delete(n.id); n.children?.forEach(forget); n.modifiers?.forEach(forget); };
                forget(this);
            },
            toJSON() { return target; }
        };
        byId.set(target, handle);
        siblings?.push(handle);
        return handle;
    }
    function element(record, siblings, placement = {}) {
        const handle = node(record, siblings), target = record.id;
        const children = [], modifiers = [];
        const placements = new Map((record.arrangement?.placements ?? []).map(p => [p.childId, p.state]));
        for (const item of record.modifiers ?? []) node(item, modifiers);
        for (const child of record.children ?? []) element(child, children, placements.get(child.id));
        const bounds = metrics.get(target);
        Object.defineProperties(handle, {
            children: {get: () => children.slice()}, modifiers: {get: () => modifiers.slice()},
            placement: {get: () => copy(placement)}, bounds: {value: bounds ?? null}
        });
        return Object.assign(handle, {
            create(type, options = {}) {
                const {name, ...fields} = options;
                const id = alias(); type = qualify(type);
                emit({op:'createElement', type, parent:target, name, fields, as:id});
                return element({type, id, name, state:copy(fields)}, children);
            },
            modifier(type, fields = {}) {
                const id = alias(); type = qualify(type);
                emit({op:'addModifier', target, type, fields, as:id});
                return node({type, id, state:copy(fields)}, modifiers);
            },
            place(fields) { emit({op:'setPlacement', target, fields}); Object.assign(placement, copy(fields)); return this; },
            layout(type, fields = {}) {
                const id = alias(); type = qualify(type);
                emit({op:'setArrangement', target, type, fields, as:id});
                return node({type, id, state:copy(fields)});
            }
        });
    }
    const variables = [];
    function variable(record) {
        const v = node(record, variables);
        Object.defineProperties(v, {kind:{value:record.kind}, value:{get:()=>copy(record.value)}});
        v.setValue = value => { emit({op:'setVariable', target:v.id, value}); record.value = copy(value); return v; };
        return v;
    }
    for (const v of document.variables ?? []) variable(v);
    const root = element(document.root);
    const scene = {
        root, create: root.create,
        get: id => id === 'root' ? root : byId.get(id),
        get selection() { return (view?.selection ?? []).map(id => byId.get(id)).filter(Boolean); },
        get variables() { return variables.slice(); },
        variable(name, kind, value) {
            const id = alias(); emit({op:'createVariable', as:id, name, kind, value});
            return variable({id, name, kind, value:copy(value)});
        },
        elements(type) {
            const result = [], filter = type && qualify(type);
            function visit(parent) {
                for (const child of parent.children) {
                    if (!filter || child.type === filter) result.push(child);
                    visit(child);
                }
            }
            visit(root); return result;
        },
        patch: emit
    };
    const canvas = view && {width:view.width, height:view.height,
        contains: r => !!r && r.x >= 0 && r.y >= 0 && r.x+r.width <= view.width && r.y+r.height <= view.height};
    const driver = (type, fields = {}, stacks = {}) => ({type:qualify(type), fields, stacks});
    driver.variable = v => ({variable:typeof v === 'string' ? v : v.id});
    const result = run(scene, canvas, driver);
    if (result && typeof result.then === 'function') throw new Error('Scripts must be synchronous');
    return JSON.stringify({operations, result:result ?? null});
})
