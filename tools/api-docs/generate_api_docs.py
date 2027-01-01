#!/usr/bin/env python3
"""P13: the API reference and the Postman collection, both generated from the OpenAPI document.

Usage (from this folder, with the API running):
  curl -o swagger.json http://localhost:5206/swagger/v1/swagger.json
  python3 generate_api_docs.py --swagger swagger.json --out ../../Docs

Writes Docs/API_REFERENCE.md and Docs/HrSystem.postman_collection.json. Never edit them by hand:
change the controllers (XML comments, attributes) and run this again.
"""
import argparse, json, os, re
from collections import OrderedDict

METHODS = ['get', 'post', 'put', 'patch', 'delete']


def ref_name(ref):
    return ref.split('/')[-1]


def resolve(schema, comps):
    while isinstance(schema, dict) and '$ref' in schema:
        schema = comps.get(ref_name(schema['$ref']), {})
    return schema or {}


def type_label(schema, comps):
    if not schema:
        return 'any'
    if '$ref' in schema:
        return ref_name(schema['$ref'])
    if 'allOf' in schema and schema['allOf']:
        return type_label(schema['allOf'][0], comps)
    t = schema.get('type')
    if t == 'array':
        return type_label(schema.get('items', {}), comps) + '[]'
    fmt = schema.get('format')
    label = f'{t}({fmt})' if fmt else (t or 'object')
    if schema.get('nullable'):
        label += '?'
    return label


def example(schema, comps, depth=0, seen=()):
    if depth > 4:
        return None
    if '$ref' in schema:
        name = ref_name(schema['$ref'])
        if name in seen:
            return None
        return example(comps.get(name, {}), comps, depth + 1, seen + (name,))
    if 'allOf' in schema and schema['allOf']:
        return example(schema['allOf'][0], comps, depth, seen)
    if 'enum' in schema:
        return schema['enum'][0]
    t, fmt = schema.get('type'), schema.get('format')
    if t == 'object' or 'properties' in schema:
        return OrderedDict((k, example(v, comps, depth + 1, seen)) for k, v in (schema.get('properties') or {}).items())
    if t == 'array':
        item = example(schema.get('items', {}), comps, depth + 1, seen)
        return [] if item is None else [item]
    if t == 'string':
        return {'uuid': '00000000-0000-0000-0000-000000000000', 'date-time': '2027-01-01T08:00:00Z',
                'date': '2027-01-01', 'binary': None}.get(fmt, 'string')
    if t == 'integer':
        return 0
    if t == 'number':
        return 0.0
    if t == 'boolean':
        return False
    return None


def operations(sw):
    for path, item in sw.get('paths', {}).items():
        for method in METHODS:
            op = item.get(method)
            if op:
                tag = (op.get('tags') or ['Other'])[0]
                yield tag, method, path, op


def body_of(op, comps):
    content = (op.get('requestBody') or {}).get('content') or {}
    for media in ('application/json', 'multipart/form-data', 'application/x-www-form-urlencoded'):
        if media in content:
            return media, content[media].get('schema') or {}
    return None, None


def write_reference(sw, out):
    comps = sw.get('components', {}).get('schemas', {})
    groups = OrderedDict()
    for tag, method, path, op in sorted(operations(sw), key=lambda o: (o[0].lower(), o[2].lower(), METHODS.index(o[1]))):
        groups.setdefault(tag, []).append((method, path, op))

    total = sum(len(v) for v in groups.values())
    lines = [
        '# HR System API reference',
        '',
        '> Generated from the OpenAPI document by `tools/api-docs/generate_api_docs.py`. Do not edit by hand.',
        '',
        f'{total} operations in {len(groups)} groups. Base URL: `https://<host>/` (every route below starts with `/api/`).',
        '',
        '## Conventions',
        '',
        '- **Auth:** `Authorization: Bearer <accessToken>` from `POST /api/Auth/login`; renew with `POST /api/Auth/refresh`. '
        'Who may call what is the permission matrix in `PHASES_ROADMAP.md` section 10.',
        '- **Language:** `Accept-Language: ar` or `en` picks the language of messages and bilingual fields.',
        '- **SuperAdmin:** sends `X-Organization-Id` to act inside one organization.',
        '- **Envelope:** `{ "success": bool, "message": string, "data": ..., "errors": [string] }`. '
        'Lists are paged: `pageNumber`, `pageSize` (at most 100), and the answer has `items`, `totalCount`, `totalPages`.',
        '- **Errors:** 400 invalid input, 401 not signed in, 403 not allowed or outside your branch or organization, '
        '404 not found, 409 changed by someone else, 429 too many requests.',
        '- **Tracing:** every response carries `X-Correlation-ID`; quote it when reporting a problem.',
        '- **Health:** `GET /health` (anonymous) reports the database and file storage.',
        '',
        '## Groups',
        '',
    ]
    for tag, ops in groups.items():
        anchor = re.sub(r'[^a-z0-9-]', '', tag.lower().replace(' ', '-'))
        lines.append(f'- [{tag}](#{anchor}) ({len(ops)})')
    lines.append('')

    for tag, ops in groups.items():
        lines += [f'## {tag}', '']
        for method, path, op in ops:
            lines.append(f'### `{method.upper()} {path}`')
            lines.append('')
            summary = (op.get('summary') or op.get('description') or '').strip()
            if summary:
                lines += [summary.replace('\n', ' '), '']
            params = op.get('parameters') or []
            if params:
                lines += ['| Parameter | In | Type | Required |', '|---|---|---|---|']
                for p in params:
                    lines.append(f"| `{p['name']}` | {p.get('in', '')} | {type_label(p.get('schema', {}), comps)} | "
                                 f"{'yes' if p.get('required') else 'no'} |")
                lines.append('')
            media, schema = body_of(op, comps)
            if media:
                resolved = resolve(schema, comps)
                props = resolved.get('properties') or {}
                required = set(resolved.get('required') or [])
                lines.append(f'Body ({media}): `{type_label(schema, comps)}`')
                lines.append('')
                if props:
                    lines += ['| Field | Type | Required |', '|---|---|---|']
                    for name, p in props.items():
                        lines.append(f"| `{name}` | {type_label(p, comps)} | {'yes' if name in required else 'no'} |")
                    lines.append('')
            ok = next((r for c, r in (op.get('responses') or {}).items() if c.startswith('2')), None)
            if ok and ok.get('content'):
                sch = next(iter(ok['content'].values())).get('schema') or {}
                lines += [f'Response: `{type_label(sch, comps)}`', '']

    with open(os.path.join(out, 'API_REFERENCE.md'), 'w', encoding='utf-8', newline='\n') as f:
        f.write('\n'.join(lines).rstrip() + '\n')
    return total


def write_postman(sw, out):
    comps = sw.get('components', {}).get('schemas', {})
    folders = OrderedDict()
    for tag, method, path, op in sorted(operations(sw), key=lambda o: (o[0].lower(), o[2].lower(), METHODS.index(o[1]))):
        segments = [re.sub(r'^\{(.+)\}$', r':\1', s) for s in path.strip('/').split('/')]
        request = OrderedDict([
            ('method', method.upper()),
            ('header', [{'key': 'Accept-Language', 'value': '{{language}}'}]),
            ('url', OrderedDict([
                ('raw', '{{baseUrl}}/' + '/'.join(segments)),
                ('host', ['{{baseUrl}}']),
                ('path', segments),
                ('variable', [{'key': s[1:], 'value': ''} for s in segments if s.startswith(':')]),
                ('query', [{'key': p['name'], 'value': '', 'disabled': not p.get('required')}
                           for p in op.get('parameters') or [] if p.get('in') == 'query']),
            ])),
        ])
        media, schema = body_of(op, comps)
        if media == 'application/json':
            request['header'].append({'key': 'Content-Type', 'value': 'application/json'})
            request['body'] = {'mode': 'raw', 'raw': json.dumps(example(schema, comps), indent=2, ensure_ascii=False),
                               'options': {'raw': {'language': 'json'}}}
        elif media:
            props = resolve(schema, comps).get('properties') or {}
            request['body'] = {'mode': 'formdata', 'formdata': [
                {'key': k, 'type': 'file' if v.get('format') == 'binary' else 'text', 'value': ''} for k, v in props.items()]}
        if path.lower() == '/api/auth/login':
            request['auth'] = {'type': 'noauth'}
        item = OrderedDict([('name', f'{method.upper()} {path}'), ('request', request)])
        if path.lower() == '/api/auth/login':
            item['event'] = [{'listen': 'test', 'script': {'type': 'text/javascript', 'exec': [
                'const body = pm.response.json();',
                'const data = body.data || body;',
                'if (data.accessToken) { pm.collectionVariables.set("token", data.accessToken); }',
                'if (data.refreshToken) { pm.collectionVariables.set("refreshToken", data.refreshToken); }',
            ]}}]
        folders.setdefault(tag, []).append(item)

    collection = OrderedDict([
        ('info', OrderedDict([
            ('name', 'HR System API'),
            ('description', 'Generated from the OpenAPI document by tools/api-docs/generate_api_docs.py. '
                            'Run "POST /api/Auth/login" first: it stores the token for every other request.'),
            ('schema', 'https://schema.getpostman.com/json/collection/v2.1.0/collection.json'),
        ])),
        ('auth', {'type': 'bearer', 'bearer': [{'key': 'token', 'value': '{{token}}', 'type': 'string'}]}),
        ('variable', [
            {'key': 'baseUrl', 'value': 'http://localhost:5206'},
            {'key': 'language', 'value': 'ar'},
            {'key': 'token', 'value': ''},
            {'key': 'refreshToken', 'value': ''},
        ]),
        ('item', [OrderedDict([('name', tag), ('item', items)]) for tag, items in folders.items()]),
    ])
    with open(os.path.join(out, 'HrSystem.postman_collection.json'), 'w', encoding='utf-8', newline='\n') as f:
        json.dump(collection, f, indent=2, ensure_ascii=False)
        f.write('\n')


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--swagger', required=True)
    ap.add_argument('--out', required=True)
    args = ap.parse_args()
    with open(args.swagger, encoding='utf-8') as f:
        sw = json.load(f)
    total = write_reference(sw, args.out)
    write_postman(sw, args.out)
    print(f'{total} operations written to {args.out}')


if __name__ == '__main__':
    main()
