#!/usr/bin/env python3
"""P10 route audit: every backend route must have a web or mobile caller, or a reason.

Usage:
  python3 route_audit.py --swagger swagger.json --web ../../../hr/src/app --mobile ../../../mobile/lib

swagger.json comes from a running API: GET /swagger/v1/swagger.json.
Exit code 1 when a route has no caller and is not in whitelist.json,
or when a whitelisted route now has a caller (remove it from the whitelist).
"""
import argparse, json, os, re, sys

HERE = os.path.dirname(os.path.abspath(__file__))


def norm(p):
    p = p.lower().split('?')[0].rstrip('/')
    p = re.sub(r'^/?api/', '', p).lstrip('/')
    return re.sub(r'\{[^}]+\}', '{x}', p)


def same(a, b):
    ap, bp = a.split('/'), b.split('/')
    return len(ap) == len(bp) and all(x == y or '{x}' in (x, y) for x, y in zip(ap, bp))


def collect(root, exts, routes):
    used = set()
    for r, _, fs in os.walk(root):
        for f in fs:
            if not f.endswith(exts) or f.endswith('.spec.ts') or '.g.dart' in f:
                continue
            s = open(os.path.join(r, f), encoding='utf-8').read()
            # private readonly fooUrl = `${base}Foo`; then `${this.fooUrl}/x`
            for var, suffix in re.findall(r"(\w+Url)\s*=\s*`\$\{[^}]+\}([A-Za-z/\-]+)`", s):
                s = s.replace('${this.' + var + '}', suffix)
            for m in re.finditer(r"`\$\{this\.(?:api|apiBaseUrl|baseUrl|apiUrl|base)\}([a-zA-Z][^`]*)`", s):
                used.add(norm(re.sub(r'\$\{[^}]*\}', '{x}', m.group(1))))
            for m in re.finditer(r"[`'\"](?:\$\{[^}]*\}|\$[a-zA-Z_]+)?/?((?:api/)?(?:[A-Z][A-Za-z]+|auth|employees|attendance|payroll|users|lookups|organizations|branches|devices)[A-Za-z0-9/_\-\$\{\}\.\?=&]*)[`'\"]", s):
                raw = m.group(1)
                if '/' not in raw and raw[0].islower():
                    continue
                p = norm(re.sub(r'\$[a-zA-Z_]+', '{x}', re.sub(r'\$\{[^}]*\}', '{x}', raw)))
                if p.count('/') == 0 and p not in routes:
                    continue
                used.add(p)
    return used


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--swagger', required=True)
    ap.add_argument('--web', required=True)
    ap.add_argument('--mobile')
    ap.add_argument('--whitelist', default=os.path.join(HERE, 'whitelist.json'))
    a = ap.parse_args()

    sw = json.load(open(a.swagger, encoding='utf-8-sig'))
    routes = {}
    for path, ops in sw['paths'].items():
        routes.setdefault(norm(path), []).extend(v.upper() for v in ops)

    used = collect(a.web, ('.ts',), routes)
    if a.mobile and os.path.isdir(a.mobile):
        used |= collect(a.mobile, ('.dart',), routes)

    unused = sorted(r for r in routes if not any(same(r, u) for u in used))
    wl = {norm(k): v for k, v in json.load(open(a.whitelist, encoding='utf-8')).items()}

    missing = [r for r in unused if r not in wl]
    stale = [r for r in wl if r not in unused]
    print(f'routes: {len(routes)}  without caller: {len(unused)}  whitelisted: {len(wl)}')
    for r in missing:
        print(f'  NO CALLER, NOT WHITELISTED: {" ".join(routes[r])} {r}')
    for r in stale:
        print(f'  STALE WHITELIST ENTRY (now used or removed): {r}')
    return 1 if missing or stale else 0


if __name__ == '__main__':
    sys.exit(main())
