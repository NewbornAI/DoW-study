#!/usr/bin/env python3
"""Checks the launcher without the game: ./test_bench.py"""
import json, tempfile
from pathlib import Path
import bench

UNIT = {'name': 'a', 'unit': 'unit_ork_x', 'slot': 1, 'at': [0, 10]}
FOE = {'name': 'b', 'unit': 'unit_spm_x', 'slot': 2, 'at': [0, -10]}
BASE = {'map': 'm', 'units': [UNIT, FOE]}


def wrong(job, word):
    try: bench.jobs(job)
    except bench.Mistake as e: assert word in str(e), f'{e} does not say {word}'
    else: raise AssertionError(f'accepted: {job}')


for f in (bench.HERE / 'scenarios').glob('*.json'): assert bench.jobs(json.loads(f.read_text())), f

j = bench.jobs({**BASE, 'origin': [100, 200], 'units': [{**UNIT, 'count': 3, 'spacing': 5}, FOE], 'walls': [[[0, 0], [1, 0], [0, 1]]], 'orders': [{'who': 'a', 'do': 'move', 'to': [1, 2]}]})[0]
a = [u for u in j['units'] if u['group'] == 'a']
assert [u['name'] for u in a] == ['a1', 'a2', 'a3'] and [u['x'] for u in a] == [95, 100, 105] and {u['y'] for u in a} == {210} and a[0]['facing'] == -90
assert j['walls'] == [[100, 200, 101, 200, 100, 201]] and (j['orders'][0]['x'], j['orders'][0]['y']) == (101, 202) and j['slots'][0]['faction'] == 'Ork'
assert [x['id'] for x in bench.jobs({**BASE, 'id': 'z', 'seeds': [4, 5]})] == ['z-4', 'z-5']
assert [x['seconds'] for x in bench.jobs({**BASE, 'seconds': 9, 'runs': [{}, {'seconds': 8}]})] == [9, 8]

wrong({**BASE, 'colour': 1}, 'colour'); wrong({'units': [UNIT]}, 'map'); wrong({**BASE, 'units': [UNIT, {**FOE, 'name': 'a'}]}, 'same name')
wrong({**BASE, 'orders': [{'who': 'c', 'do': 'stop'}]}, 'c'); wrong({**BASE, 'orders': [{'who': 'a', 'do': 'dance'}]}, 'dance'); wrong({**BASE, 'orders': [{'who': 'a', 'do': 'move'}]}, 'to')
wrong({**BASE, 'units': [{**UNIT, 'slot': 3}]}, 'slot'); wrong({**BASE, 'units': [{**UNIT, 'health': 0}]}, 'health'); wrong({'runs': [{**BASE, 'id': 'x'}, {**BASE, 'id': 'x'}]}, 'twice')
wrong({'map': 'm', 'slots': [{'faction': 'Tyranid'}, {'faction': 'Ork'}]}, 'faction'); wrong({'map': 'm', 'orders': [], 'slots': [{'faction': 'Ork'}] * 2}, 'only with units')

with tempfile.TemporaryDirectory() as d:
    p, q = Path(d, 'p'), Path(d, 'q'); s = {'t': 1, 'what': 'state', 'units': [1, 1], 'sums': {'A': 1, 'B': 2}}
    def two(x, y): p.write_text(json.dumps(x) + '\n'); q.write_text(json.dumps(y) + '\n'); return bench.difference(p, q)
    assert two(s, s) is None and 'of B' in two(s, {**s, 'sums': {'A': 1, 'B': 3}}) and 'other systems' in two(s, {**s, 'sums': {'A': 1}})
    p.write_text(''); assert 'never began' in bench.difference(p, q)
print('all well')
