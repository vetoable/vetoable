# Independent implementation of ADR 0029 sections 2-4, written from the ADR's words (not from the C# code).
import hashlib, json, sys

def utf16_units(s):
    b = s.encode('utf-16-le', 'surrogatepass')
    return [int.from_bytes(b[i:i+2], 'little') for i in range(0, len(b), 2)]

def cstr(s):
    if s is None: return 'null'
    out = ['"']
    u = utf16_units(s); i = 0
    simple = {0x22: '\\"', 0x5c: '\\\\', 8: '\\b', 9: '\\t', 10: '\\n', 12: '\\f', 13: '\\r'}
    while i < len(u):
        c = u[i]
        if c in simple: out.append(simple[c])
        elif c < 0x20: out.append('\\u%04x' % c)
        elif 0xD800 <= c <= 0xDBFF and i + 1 < len(u) and 0xDC00 <= u[i+1] <= 0xDFFF:
            out.append(chr(0x10000 + ((c - 0xD800) << 10) + (u[i+1] - 0xDC00))); i += 1
        elif 0xD800 <= c <= 0xDFFF: out.append('\\u%04x' % c)
        else: out.append(chr(c))
        i += 1
    out.append('"')
    return ''.join(out)

def arr(items): return '[' + ','.join(items) + ']'
def obj(members): return '{' + ','.join(cstr(k) + ':' + v for k, v in members) + '}'
def sha(text): return hashlib.sha256(text.encode('utf-8')).hexdigest()
def key16(s): return utf16_units(s or '')

def diff_text(d, alg, record):
    changes = sorted(d['changes'], key=lambda c: (key16(c['entity']), key16(c['key'])))
    cs = []
    for c in changes:
        fields = sorted(c['fields'], key=lambda f: key16(f['field']))
        f = arr(arr([cstr(x['field']), cstr(x.get('before')), cstr(x.get('after')), cstr(x.get('ref'))]) for x in fields)
        m = [('e', cstr(c['entity'])), ('k', cstr(c['key'])), ('t', cstr(c['kind']))]
        if record: m.append(('n', cstr(c.get('displayName'))))
        m.append(('f', f))
        cs.append(obj(m))
    effects = sorted(d.get('effects', []), key=lambda e: (key16(e['kind']), key16(e['description']), key16(e.get('payloadJson', '{}'))))
    xs = [arr([cstr(e['kind']), cstr(e['description']), cstr(e.get('payloadJson', '{}'))]) for e in effects]
    m = [('alg', cstr(alg)), ('c', arr(cs)), ('x', arr(xs))]
    # ADR 0029 section 3, D: the stamped declarations of the entities in the diff, ordered by UTF-16 code units; no member at all when there are none
    if d.get('declared'): m.append(('d', arr(cstr(x) for x in sorted(d['declared'], key=key16))))
    if record: m.append(('r', arr(cstr(r) for r in d.get('replay', []))))
    return obj(m)

def audit_text(prev, e):
    return arr(cstr(x) for x in ['vetoable-audit-2', prev, str(e['seq']), e['changeSetId'], e['event'], e['actor'], e['atUtc'], e['payloadJson']])

spec = json.load(open(sys.argv[1]))
extra = {
  "name": "version 2 only: the two forms of e-acute are different values, U+2028, a slash, U+007F and a NUL are written as the ADR says, a display name and a replay tape are outside the fingerprint and inside the record digest",
  "diff": {"changes": [{"entity": "Note", "key": "7", "kind": "Modified", "displayName": "Café \"Zoë\" <1>",
            "fields": [{"field": "Text", "before": "é", "after": "e\u0301"}, {"field": "Path", "before": "a/b\u2028c", "after": "x\u007fy\u0000z"}]}],
           "effects": [{"kind": "email", "description": "R&D's <news> + more", "payloadJson": "{\"to\":\"{{field Customer 2 Email}}\"}"}],
           "replay": ["t:2027-01-12T09:14:03.4821170+00:00", "g:5f0c2b1e-8a43-4c7e-9d10-3b6f2a7c4e01"]}}
declared = {
  "name": "version 2 only: stamped declarations of the diff's entities are a section d after x (and before r in the record digest), ordered; a stamped value reads (set when applied)",
  "diff": {"changes": [{"entity": "Ledger", "key": "7", "kind": "Modified", "displayName": "Ledger 7",
            "fields": [{"field": "Title", "before": "a", "after": "b"}, {"field": "LastModified", "before": "(set when applied)", "after": "(set when applied)"}]}],
           "effects": [], "replay": ["t:2027-01-12T09:14:03.4821170+00:00"],
           "declared": ["Ledger.Version:token", "Ledger.LastModified:time", "Ledger.LastModifiedBy:person", "Ledger.CreatedAt:time"]}}
out = {"$comment": "Known answers for ADR 0029 (fingerprint version 2, the record digest, audit hash version 2). Computed by a separate script written from the ADR's words, then compared with the library. FROZEN: a change here is a new format version, never an edit.",
       "fingerprint": [], "auditChain": []}
for v in spec['fingerprint'] + [extra, declared]:
    d = v['diff']
    t, r = diff_text(d, 'vetoable-diff-2', False), diff_text(d, 'vetoable-diff-record-2', True)
    out['fingerprint'].append({"name": v['name'], "diff": d, "canonical": t, "fingerprint": "v2:" + sha(t), "recordCanonical": r, "record": "v2:" + sha(r)})
cs = "5f0c2b1e-8a43-4c7e-9d10-3b6f2a7c4e01"
fp = out['fingerprint'][0]['fingerprint']
entries = [
  (1, "Proposed", "priya via agent:assistant", "2027-01-12T09:14:03.482117Z", '{"actionName":"catalog.price","signatureHash":"sig","argumentsHash":"' + sha('{"id":99,"price":189.99}') + '","fingerprint":"' + fp + '","record":"' + out['fingerprint'][0]['record'] + '","requiredApprovals":2,"expiresAtUtc":"2027-01-19T09:14:03.482117Z","modelHash":null,"revertOf":null,"initiator":"Agent"}'),
  (2, "ApprovalAdded", "marcus", "2027-01-12T09:31:40.905300Z", '{"reason":"Matches the \\"January\\" promotion | café \U0001F600","fingerprint":"' + fp + '","selfApprovalInDevelopment":false}'),
  (5, "Approved", "a|b", "2027-01-12T10:02:11.000000Z", '{"reason":null,"fingerprint":"' + fp + '","selfApprovalInDevelopment":false}'),
  (6, "Applied", "vetoable:system", "2027-01-12T10:02:11.118042Z", '{"fingerprint":"' + fp + '","appliedRecord":"' + out['fingerprint'][0]['record'] + '"}'),
]
prev = "0" * 64
for seq, ev, actor, at, payload in entries:
    e = {"seq": seq, "changeSetId": cs, "event": ev, "actor": actor, "atUtc": at, "payloadJson": payload, "prevHash": prev, "hashVersion": 2}
    t = audit_text(prev, e); e["hash"] = sha(t)
    out['auditChain'].append({"entry": e, "hashedText": t})
    prev = e["hash"]
json.dump(out, open(sys.argv[2], 'w'), ensure_ascii=False, indent=2)
lone = "a\ud83d|b"
print("LONE", cstr(lone), sha(cstr(lone)))
ld = {"changes": [{"entity": "E", "key": "1", "kind": "Added", "fields": [{"field": "F", "before": None, "after": "x\ud83dy"}]}], "effects": []}
print("LONEDIFF", "v2:" + sha(diff_text(ld, 'vetoable-diff-2', False)))
ld2 = {"changes": [{"entity": "E", "key": "1", "kind": "Added", "fields": [{"field": "F", "before": None, "after": "x\ud83cy"}]}], "effects": []}
print("LONEDIFF2", "v2:" + sha(diff_text(ld2, 'vetoable-diff-2', False)))
