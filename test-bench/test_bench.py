#!/usr/bin/env python3
"""Checks the launcher without the game: ./test_bench.py"""
import json, os, subprocess, sys, tempfile, time
from pathlib import Path
os.environ['DOW4_BENCH_HOME'] = (HOME := tempfile.TemporaryDirectory()).name       # never the real copy
for v in ('STEAM_DIR', 'DOW4_DIR', 'DOW4_PROTON', 'DOW4_RUNTIME'): os.environ.pop(v, None)
import bench, game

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

# Steam in one place, the game on a second disk, another Proton with its own runtime
with tempfile.TemporaryDirectory() as d:
    d = Path(d).resolve(); steam, disk = d / 'home/.steam/root', d / 'disk 2'; common = disk / 'steamapps/common'
    def put(p, text=''): p.parent.mkdir(parents=True, exist_ok=True); p.write_text(text)
    put(steam / 'steamapps/libraryfolders.vdf', f'"0" {{ "path" "{steam}" }} "1" {{ "path"\t\t"{disk}" }}')
    put(disk / 'steamapps/appmanifest_2272360.acf', '"installdir" "Dow"'); put(common / 'Dow/DawnOfWar4/DawnOfWar4.exe')
    put(disk / 'steamapps/appmanifest_77.acf', '"installdir" "Runtime"'); put(common / 'Runtime/_v2-entry-point')
    put(steam / 'compatibilitytools.d/GE-Proton1/proton'); put(steam / 'compatibilitytools.d/GE-Proton1/toolmanifest.vdf', '"require_tool_appid" "77"')
    was, os.environ['HOME'] = os.environ['HOME'], str(d / 'home'); m = game.find()
    assert (m['steam'], m['game'], m['runtime']) == (str(steam), str(common / 'Dow/DawnOfWar4'), str(common / 'Runtime/_v2-entry-point')) and 'GE-Proton1' in m['proton'], m
    put(common / 'Proton - Experimental/proton')
    assert game.find(m)['proton'] == m['proton'] and 'Experimental' in game.find()['proton']                  # a choice in machine.json stays
    assert game.find({**m, 'game': '/gone', 'reserveGb': 3, 'needGb': {'lean': 6}})['game'] == m['game'] and game.find({'reserveGb': 3})['reserveGb'] == 3
    os.environ['HOME'] = was

# the watcher: leaves a "game" alone while there is room, closes it when there is not, and says so
bench.CONFIG.mkdir(parents=True)
fake = lambda: subprocess.Popen([sys.executable, '-c', 'import time; x = b"1" * 300_000_000; time.sleep(60)'], env={**os.environ, 'WINEPREFIX': f'{bench.COPY.prefix}/pfx/'})
watcher = lambda floor: subprocess.Popen([sys.executable, game.__file__, 'watch', bench.HOME, bench.NOTES, str(floor)])
g = fake(); w = watcher(0); time.sleep(3.5)
assert g.poll() is None and .25 < game.seen(bench.NOTES)['peakGb'] < .5 and 'low' not in game.seen(bench.NOTES), game.seen(bench.NOTES)
bench.trouble(); g.kill(); g.wait(); assert w.wait(10) == 0
g = fake(); w = watcher(10**6); assert g.wait(10) == -9; w.wait(10)
try: bench.trouble()
except bench.Mistake as e: assert 'froze' in str(e)
else: raise AssertionError('no word about memory')
with tempfile.TemporaryDirectory() as d:       # with a result in hand, it asks for a fresh game instead of giving up
    (bench.CONFIG / 'log').mkdir(); (bench.CONFIG / 'log/a.jsonl').write_text(''); (bench.CONFIG / 'results.jsonl').write_text('{"id": "a"}\n')
    assert bench.collect([{'id': 'a'}, {'id': 'b'}], Path(d), lambda: False, False) == ([{'id': 'a'}], False)
print('all well')
