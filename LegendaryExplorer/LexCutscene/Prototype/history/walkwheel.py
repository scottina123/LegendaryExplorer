import json, math, collections
nodes = {}
for l in open('nodes.jsonl', encoding='utf-8'):
    d = json.loads(l)
    nodes[(d['conversationId'], d['id'])] = d
out = []
for (cid, nid), d in nodes.items():
    if d['kind'] != 'entry' or 'timeline' not in d: continue
    reps = d.get('replies', [])
    if len(reps) < 2: continue  # a real wheel follows
    for t in d['timeline']['tracks']:
        if t['kind'] != 'actor_move' or len(t['keys']) < 2: continue
        p0, p1 = t['keys'][0]['pos'], t['keys'][-1]['pos']
        dist = math.hypot(p1[0]-p0[0], p1[1]-p0[1])
        if dist < 150: continue
        facing = [x for x in d['timeline']['tracks'] if x['kind'] == 'facing']
        nxt = []
        for r in reps:
            rn = nodes.get((cid, r['target']))
            if rn and 'timeline' in rn:
                has = any(x['kind'] == 'actor_move' and x['actor'] == t['actor'] for x in rn['timeline']['tracks'])
                nxt.append(has)
        out.append((cid, nid, t['actor'], round(dist), round(d['timeline']['length'],1), t['keys'][-1]['t'], [(f['actor'], [(k['t'], k.get('nmStageNode')) for k in f['keys']]) for f in facing], nxt))
print(len(out))
for o in out[:40]: print(o)
