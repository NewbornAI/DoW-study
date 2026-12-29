#!/usr/bin/env python3
"""Test bench for Dawn of War IV: AI matches and hand-made scenarios, without a window and faster than real time, or live in an open game.

  bench.py setup                    build the plugin and make a private copy of the game (again after every update of the game)
  bench.py run FILE [--mod PATH]    play the jobs in FILE, results in runs/
  bench.py live FILE [--mod PATH]   the same in a window that stays open; then "send" plays more in it (--headless: no window, just no waiting for the start)
  bench.py send FILE                play FILE in the open game
  bench.py stop                     close the open game
  bench.py show RUN [JOB]           a run's logs as text
  bench.py compare RUN RUN          are two runs the same? If not: from when, and in what
  bench.py catalog [WORD] [--mod PATH]   names of units, structures and maps that contain WORD

From Python: import bench; results = bench.play([{...}, {...}])
What a FILE can say is in README.md. Needs Linux, Steam running, and the game with BepInEx."""
import argparse, copy, datetime, fcntl, json, math, os, re, shutil, signal, subprocess, sys, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
STEAM = Path(os.environ.get('STEAM_DIR', Path.home() / '.local/share/Steam'))
APP, APPS = '2272360', STEAM / 'steamapps'
PROGRAM = Path(os.environ.get('DOW4_DIR', APPS / 'common/DawnOfWar4/DawnOfWar4')).resolve()   # the folder with DawnOfWar4.exe
ROOT = PROGRAM.parent                                                                         # and the one around it, with the game's data
PROTON = Path(os.environ.get('DOW4_PROTON', APPS / 'common/Proton - Experimental/proton'))
RUNTIME = Path(os.environ.get('DOW4_RUNTIME', APPS / 'common/SteamLinuxRuntime_4/_v2-entry-point'))
HOME = Path(os.environ.get('DOW4_BENCH_HOME', Path.home() / '.cache/dow4-test-bench'))        # the private copy: about 1 GB
GAME, PREFIX = HOME / 'game/DawnOfWar4', HOME / 'compat'
CONFIG, PLUGINS = GAME / 'BepInEx/config/TestBench', GAME / 'BepInEx/plugins'
DLL, RUNS = HERE / 'plugin/bin/Release/net6.0/TestBench.dll', HERE / 'runs'
NEED_GB, SILENT = 7, 240        # free memory for a game; seconds without a sign of life before it is given up

FACTIONS = {'spm': 'SpaceMarine', 'ork': 'Ork', 'nec': 'Necron', 'adm': 'AdeptusMechanicus'}
ORDERS = {'move', 'attack-move', 'attack', 'stop', 'retreat', 'capture', 'ability'}
JOB = {'id', 'map', 'seed', 'seeds', 'slots', 'seconds', 'log', 'checksums', 'speed', 'reload', 'origin', 'units', 'structures', 'walls', 'orders', 'reveal', 'until', 'about'}
UNIT = {'name', 'unit', 'slot', 'at', 'facing', 'health', 'upgrades', 'count', 'spacing'}
ORDER = {'at', 'every', 'when', 'below', 'who', 'do', 'target', 'to', 'ability', 'queue'}


class Mistake(Exception): pass


# ---------- what a file says ----------

def names(x): return [x] if isinstance(x, str) else list(x or [])


def jobs(data):
    """The jobs of a file for the plugin: defaults filled in, groups unfolded, places from "origin" on the map, one job for each seed. A mistake shows here, not in the game."""
    data = {'runs': data} if isinstance(data, list) else data if 'runs' in data else {'runs': [data]}
    out, seen = [], set()
    for i, own in enumerate(data['runs']):
        j = copy.deepcopy({**{k: v for k, v in data.items() if k != 'runs'}, **own}); j.setdefault('id', f'job{i + 1}')
        def bad(why): raise Mistake(f"{j['id']}: {why}")
        def known(what, have, allowed):
            if extra := set(have) - allowed: bad(f"{what}: unknown {', '.join(sorted(extra))}; there are {', '.join(sorted(allowed))}")
        known('job', j, JOB)
        if not re.fullmatch(r'[\w.-]+', j['id']): bad('id: only letters, digits, . _ -')
        if 'map' not in j: bad('needs a map')
        if not 1 <= j.get('seconds', 1200) <= 14400: bad('seconds: 1 to 14400')
        if j.get('log', 1) <= 0: bad('log: above 0')
        j.pop('about', None)
        if 'units' in j: scenario(j, bad, known)
        else:
            if extra := set(j) & {'structures', 'walls', 'orders', 'reveal', 'until', 'origin'}: bad(f"{', '.join(sorted(extra))}: only with units")
            if len(j.get('slots', [])) != 2: bad('needs two slots, like {"faction": "Ork", "ai": "Hard"}')
            for s in j['slots']: s.setdefault('ai', 'Hard')
        for s in j['slots']:
            known('slot', s, {'faction', 'ai', 'hero'}); s['faction'] = FACTIONS.get(s.get('faction'), s.get('faction'))
            if s['faction'] not in FACTIONS.values(): bad(f"faction: one of {', '.join(FACTIONS.values())}")
        seeds = j.pop('seeds', None)
        for s in seeds or [j.get('seed', 1)]:
            x = {**copy.deepcopy(j), 'seed': s, 'id': j['id'] + (f'-{s}' if seeds else '')}
            if x['id'] in seen: bad('this id is there twice')
            seen.add(x['id']); out.append(x)
    return out


def scenario(j, bad, known):
    ox, oy = j.pop('origin', [0, 0])
    j.setdefault('seconds', 120); j.setdefault('log', 1)
    if j.get('until', 'wiped') not in ('wiped', 'time'): bad('until: wiped or time')
    units, by = [], {1: [], 2: []}
    for u in j['units']:
        known('unit', u, UNIT)
        if u.get('slot') not in (1, 2): bad(f'unit {u}: slot 1 or 2')
        if 'unit' not in u or 'at' not in u: bad(f'{u}: needs unit and at')
        if not 0 < u.get('health', 1) <= 1: bad(f'unit {u}: health above 0, up to 1')
        if not 1 <= u.get('count', 1) <= 50: bad(f'unit {u}: count 1 to 50')
        name, n = u.get('name') or f'u{len(units) + 1}', u.get('count', 1); (x, y), gap = u['at'], u.get('spacing', 6)
        by[u['slot']].append((ox + x, oy + y))
        units.append({**{k: v for k, v in u.items() if k in ('unit', 'slot', 'facing', 'health', 'upgrades')}, 'name': name, 'n': n, 'x': ox + x, 'y': oy + y, 'gap': gap})
    middle = {s: [sum(c) / len(l) for c in zip(*l)] if l else None for s, l in by.items()}
    j['units'] = []
    for u in units:
        n, gap, to = u.pop('n'), u.pop('gap'), middle[3 - u['slot']]
        a = math.radians(u['facing']) if 'facing' in u else math.atan2(to[1] - u['y'], to[0] - u['x']) if to else 0
        u['facing'] = round(math.degrees(a), 2)
        for k in range(n):       # side by side, across the way they look
            d = (k - (n - 1) / 2) * gap
            j['units'].append({**u, 'name': u['name'] + (str(k + 1) if n > 1 else ''), 'group': u['name'], 'x': round(u['x'] - math.sin(a) * d, 3), 'y': round(u['y'] + math.cos(a) * d, 3)})
    for i, b in enumerate(j.get('structures', [])):
        known('structure', b, {'name', 'structure', 'slot', 'at'})
        if b.get('slot') not in (1, 2) or 'at' not in b or 'structure' not in b: bad('structure: needs structure, slot 1 or 2, and at')
        x, y = b.pop('at'); b.update(name=b.get('name') or f'b{i + 1}', x=ox + x, y=oy + y)
    j['walls'] = [[c for x, y in w for c in (ox + x, oy + y)] for w in j.get('walls', [])]
    if any(len(w) < 6 for w in j['walls']): bad('walls: at least three corners each')
    have = [x['name'] for x in j['units'] + j.get('structures', [])]
    if len(set(have)) != len(have): bad('two things have the same name')
    have = {*have, *(u['group'] for u in j['units']), 'slot1', 'slot2'}
    for o in j.get('orders', []):
        known('order', o, ORDER); do = o.get('do')
        if do not in ORDERS: bad(f"order {do}: there are {', '.join(sorted(ORDERS))}")
        for k in ('who', 'target', 'when'):
            if k in o:
                o[k] = names(o[k])
                if extra := set(o[k]) - have: bad(f"order {do}: nobody is called {', '.join(sorted(extra))}")
        if not o.get('who'): bad(f'order {do}: who?')
        if do in ('move', 'attack-move') and 'to' not in o: bad(f'order {do}: needs "to"')
        if do in ('attack', 'capture') and 'target' not in o: bad(f'order {do}: needs "target"')
        if do == 'ability' and 'ability' not in o: bad('order ability: which?')
        if 'to' in o: x, y = o.pop('to'); o.update(x=ox + x, y=oy + y)
    first = {s: next((u['unit'].split('_')[1] for u in j['units'] if u['slot'] == s), 'spm') for s in (1, 2)}
    j.setdefault('slots', [{'faction': first[s] if first[s] in FACTIONS else 'spm'} for s in (1, 2)])
    if len(j['slots']) != 2: bad('needs two slots')


# ---------- the copy of the game ----------

def build():
    dotnet = shutil.which('dotnet') or str(Path.home() / '.dotnet/dotnet')
    b = subprocess.run([dotnet, 'build', '-c', 'Release', str(HERE / 'plugin/TestBench.csproj'), '-v', 'q', '-nologo', f'-p:GameDir={PROGRAM}'], capture_output=True, text=True)
    if b.returncode: raise Mistake('the plugin does not build:\n' + '\n'.join(sorted({l for l in b.stdout.splitlines() if 'error' in l})[:20]))


def setup():
    if not (PROGRAM / 'BepInEx/interop').is_dir(): raise Mistake(f'{PROGRAM} has no BepInEx/interop: install BepInEx and start the game once')
    if pids(): raise Mistake('the copy is running: bench.py stop')
    build()
    # Links to the large files. Program files are hard links, for a program finds its folder from its own path; what is written to is a real copy.
    shutil.rmtree(HOME / 'game', ignore_errors=True); GAME.mkdir(parents=True)
    for p in ROOT.iterdir():
        if p != PROGRAM: (HOME / 'game' / p.name).symlink_to(p)
    for p in PROGRAM.iterdir():
        t = GAME / p.name
        if p.name == 'BepInEx':
            for d in ('core', 'interop', 'unity-libs', 'cache', 'patchers'):
                if (p / d).is_dir(): shutil.copytree(p / d, t / d)
            (t / 'config').mkdir(parents=True); [shutil.copy2(c, t / 'config') for c in (p / 'config').glob('*.cfg')]    # settings only: some plugins leave gigabytes there
        elif p.name == 'doorstop_config.ini': shutil.copy2(p, t)
        elif p.is_dir(): t.symlink_to(p)
        else:
            try: os.link(p, t)
            except OSError: shutil.copy2(p, t)       # another disk
    PLUGINS.mkdir()
    cfg = GAME / 'BepInEx/config/BepInEx.cfg'        # no console window over whatever you are doing
    if cfg.exists(): cfg.write_text(re.sub(r'(\[Logging\.Console\][^\[]*?^Enabled = )\w+', r'\1false', cfg.read_text(), flags=re.M))
    if not PREFIX.exists(): shutil.copytree(APPS / 'compatdata' / APP, PREFIX, symlinks=True)


def pids():
    """The processes of our copy, told from your own game by their Wine prefix."""
    r, want = [], {f'STEAM_COMPAT_DATA_PATH={PREFIX}'.encode(), f'WINEPREFIX={PREFIX}/pfx/'.encode()}
    for p in Path('/proc').iterdir():
        try:
            if p.name.isdigit() and int(p.name) != os.getpid() and want & set((p / 'environ').read_bytes().split(b'\0')): r.append(int(p.name))
        except OSError: pass
    return r


def kill():
    for sig, wait in ((signal.SIGTERM, 10), (signal.SIGKILL, 10)):
        for p in pids():
            try: os.kill(p, sig)
            except ProcessLookupError: pass
        end = time.time() + wait
        while time.time() < end and pids(): time.sleep(.3)


def launch(run, mods, window, folder):
    if not GAME.exists(): raise Mistake('no copy of the game yet: bench.py setup')
    if not DLL.exists(): build()
    if (GAME / 'GameAssembly.dll').stat().st_size != (PROGRAM / 'GameAssembly.dll').stat().st_size: raise Mistake('the game was updated: bench.py setup')
    if subprocess.run(['pgrep', '-x', 'steam'], capture_output=True).returncode: raise Mistake('Steam is not running')
    free = int(re.search(r'MemAvailable:\s+(\d+)', Path('/proc/meminfo').read_text())[1]) / 2**20
    if free < NEED_GB: raise Mistake(f'only {free:.0f} GB of memory free, the game needs {NEED_GB}')
    shutil.rmtree(CONFIG, ignore_errors=True); CONFIG.mkdir(parents=True)
    shutil.rmtree(PLUGINS); PLUGINS.mkdir(); shutil.copy2(DLL, PLUGINS)
    for m in map(Path, mods or []):
        if not m.exists(): raise Mistake(f'{m} is not there')
        if m.is_dir(): shutil.copytree(m, PLUGINS / m.resolve().name)
        else: shutil.copy2(m, CONFIG.parent if m.suffix == '.cfg' else PLUGINS)
    (CONFIG / 'run.json').write_text(json.dumps(run))
    env = {k: v for k, v in os.environ.items() if not k.startswith(('LD_', 'PYTHON'))}
    env.update(SteamAppId=APP, SteamGameId=APP, WINEDLLOVERRIDES='winhttp=n,b', STEAM_COMPAT_APP_ID=APP, STEAM_COMPAT_PROTON='1', STEAM_COMPAT_CLIENT_INSTALL_PATH=str(STEAM),
               STEAM_COMPAT_DATA_PATH=str(PREFIX), STEAM_COMPAT_INSTALL_PATH=str(HOME / 'game'), STEAM_COMPAT_LIBRARY_PATHS=str(APPS), STEAM_COMPAT_MOUNTS=f'{PROTON.parent}:{ROOT}:{HERE}',
               STEAM_COMPAT_TOOL_PATHS=f'{PROTON.parent}:{RUNTIME.parent}', STEAM_COMPAT_SHADER_PATH=str(APPS / 'shadercache' / APP))
    args = ([] if window else ['-batchmode', '-nographics']) + ['-logFile', f'Z:{folder}/game.txt']
    return subprocess.Popen([RUNTIME, '--verb=waitforexitandrun', '--', PROTON, 'waitforexitandrun', GAME / 'DawnOfWar4.exe', *args], env=env, cwd=GAME,
                            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True)


# ---------- playing ----------

def lines(p):
    return [json.loads(l) for l in p.read_text().splitlines() if l.startswith('{') and l.endswith('}')] if p.exists() else []


def folder_for(label):
    f = RUNS / f'{datetime.datetime.now():%Y%m%d-%H%M%S}-{label}'; f.mkdir(parents=True); return f


def collect(todo, folder, alive, echo):
    """Waits for these jobs and takes over their results and logs. Returns what came, and whether the game is still well."""
    got, sign, size = [], time.time(), None
    skip = len(lines(CONFIG / 'results.jsonl')) - len([1 for r in lines(CONFIG / 'results.jsonl') if r['id'] in {j['id'] for j in todo}])
    while len(got) < len(todo):
        up = alive(); res = [r for r in lines(CONFIG / 'results.jsonl')[skip:] if r['id'] in {j['id'] for j in todo}]
        for r in res[len(got):]:
            got.append(r); shutil.copy2(CONFIG / 'log' / f"{r['id']}.jsonl", folder)
            with (folder / 'results.jsonl').open('a') as f: f.write(json.dumps(r) + '\n')
            if echo: print(tell(r), flush=True)
        if (CONFIG / 'fatal.txt').exists(): raise Mistake('the plugin failed:\n' + (CONFIG / 'fatal.txt').read_text()[:3000])
        now = sum(p.stat().st_size for p in (CONFIG / 'log').glob('*')) if (CONFIG / 'log').exists() else 0, len(res), (CONFIG / 'status.txt').exists() and (CONFIG / 'status.txt').read_text()
        if now != size: sign, size = time.time(), now
        if len(got) < len(todo) and (not up or time.time() - sign > SILENT): return got, False
        time.sleep(.3)
    return got, True


def lock():
    HOME.mkdir(parents=True, exist_ok=True); f = open(HOME / 'lock', 'w')
    try: fcntl.flock(f, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except OSError: raise Mistake('another bench is using the copy')
    return f


def paced(todo, window):
    """In a window at normal speed, if the file doesn't say."""
    for j in todo: j.setdefault('speed', 1 if window else 0)
    return todo


def play(data, label='run', mods=(), window=False, lean=True, all_systems=False, live=False, echo=False, folder=None):
    """Plays the jobs and returns one result for each, in their order. The logs are in the folder that is named in results[i]['log'].
    A game that crashes or hangs is started again; a job that fails twice gets the end "crash"."""
    todo = paced(jobs(data), window); order = [j['id'] for j in todo]; folder = folder or folder_for(label)
    (folder / 'jobs.json').write_text(json.dumps(todo, indent=1))
    done, tries, held = {}, 0, lock()
    try:
        if pids(): raise Mistake('the copy is running: bench.py stop')
        while todo:
            run = {'lean': lean and not window, 'live': live, 'allSystems': all_systems, 'runs': todo}
            game = launch(run, mods, window, folder)
            got, well = collect(todo, folder, lambda: game.poll() is None or bool(pids()), echo)
            for r in got: done[r['id']] = r
            todo = [j for j in todo if j['id'] not in done]
            if well: break
            kill()
            tries = tries + 1 if not got else 1
            if tries == 2: done[todo[0]['id']] = {'id': todo[0]['id'], 'end': 'crash'}; todo = todo[1:]; tries = 0
            if echo and todo: print('the game crashed or hung: starting it again', flush=True)
        if not live:
            end = time.time() + 20
            while pids() and time.time() < end: time.sleep(.3)
            kill()
    except BaseException:
        kill(); raise
    finally: held.close()
    return [{**done[i], 'log': str(folder / f'{i}.jsonl')} for i in order]


def send(data, echo=False):
    """Plays the jobs in the game that "live" opened."""
    if not pids(): raise Mistake('no open game: bench.py live FILE')
    stamp, todo = f'{time.time():.0f}', paced(jobs(data), not json.loads((CONFIG / 'run.json').read_text())['lean'])
    for j in todo: j['id'] += '-' + stamp                 # the same file again and again: each time its own log
    folder = folder_for('live'); (folder / 'jobs.json').write_text(json.dumps(todo, indent=1))
    box = CONFIG / 'inbox'; box.mkdir(exist_ok=True); new = box / f'{stamp}.new'; new.write_text(json.dumps({'runs': todo})); new.rename(box / f'{stamp}.json')
    got, well = collect(todo, folder, lambda: bool(pids()), echo)
    if not well: raise Mistake('the open game does not answer any more')
    return [{**r, 'log': str(folder / f"{r['id']}.jsonl")} for r in got]


# ---------- reading ----------

def tell(r):
    if r['end'] in ('error', 'crash'): return f"{r['id']}: {r['end']} {r.get('error', '')}"
    s = f"{r['id']}: {'slot %d wins' % r['winner'] if r['winner'] else 'nobody wins'} ({r['end']}) after {r['seconds']:g} s, played in {r['playSeconds']:g} s"
    for n, u in r.get('units', {}).items(): s += f"\n    {u['slot']} {n:12} {u['health']:7.0f} of {u['max']:.0f} health, {u['models']} models, took {u['taken']:.0f}  {u['kind']}"
    return s


def text(e):
    """One line of a log for people."""
    t, w = f"{e.get('t', 0):8.2f}  ", e['what']
    if w == 'state' and isinstance(e['units'], dict):
        return t + ' | '.join(f"{n} {u['health']:.0f} ({u['models']}) @{u['x']:.0f},{u['y']:.0f} {u.get('order', '')}{' fighting' if u['fighting'] else ''}" for n, u in e['units'].items())
    if w == 'state': return t + ', '.join(f"{k} {e[k][0]:g}:{e[k][1]:g}" for k in ('units', 'structures', 'army', 'requisition', 'power', 'dominion'))
    return t + w + ' ' + ', '.join(f"{k} {' '.join(map(str, v)) if isinstance(v, list) else v}" for k, v in e.items() if k not in ('t', 'what', 'entity', 'order') and v is not None)


def show(folder, job=None):
    for p in sorted(folder.glob('*.jsonl')):
        if p.stem == 'results' or job and job != p.stem: continue
        print(f'== {p.stem}'); [print(text(e)) for e in lines(p) if e['what'] != 'job']


def difference(a, b):
    """The first line in which two logs of the same job part, or None."""
    x, y = ([e for e in lines(p) if e['what'] != 'job'] for p in (a, b))
    for p, q in zip(x, y):
        if p == q: continue
        if p.get('sums') and q.get('sums') and {k: v for k, v in p.items() if k != 'sums'} == {k: v for k, v in q.items() if k != 'sums'}:
            if p['sums'].keys() != q['sums'].keys(): return f"at {p['t']} s other systems were summed up: play both with or both without --all-systems"
            return f"at {p['t']} s in the checksums of {', '.join(k for k in p['sums'] if p['sums'][k] != q['sums'][k])}"
        return f'at {p.get("t")} s:\n  {text(p)}\n  {text(q)}'
    if len(x) == len(y): return None
    return f'one goes on after {min(x, y, key=len)[-1]["t"]} s' if x and y else 'one of them never began (see its results.jsonl)'


def compare(a, b):
    """Prints job by job. True: all the same."""
    both = sorted({p.name for p in a.glob('*.jsonl')} & {p.name for p in b.glob('*.jsonl')} - {'results.jsonl'}); same = 0
    if not both: raise Mistake('the two runs have no job in common')
    for n in both:
        d = difference(a / n, b / n); same += d is None
        k = [e for e in lines(a / n) if e['what'] == 'state']; sums = len(k[0].get('sums') or {}) if k else 0
        print(f"{n[:-6]}: {'the same in' if d is None else 'different,'} {f'{len(k)} states' + (f' with {sums} checksums each' if sums else ', no checksums') if d is None else d}")
    print(f'{same} of {len(both)} the same'); return same == len(both)


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter); s = p.add_subparsers(dest='do', required=True)
    s.add_parser('setup'); s.add_parser('stop')
    for n in ('run', 'live', 'catalog'):
        q = s.add_parser(n); q.add_argument('file' if n != 'catalog' else 'word', **({} if n != 'catalog' else {'nargs': '?', 'default': ''}))
        q.add_argument('--mod', action='append', default=[], help='a plugin to test: its DLL, its folder, or its .cfg')
        if n == 'live': q.add_argument('--headless', action='store_true')
        if n == 'run':
            q.add_argument('--full', action='store_true', help='without the shortcuts of Lean.cs: slower start, more memory')
            q.add_argument('--window', action='store_true', help='with graphics'); q.add_argument('--all-systems', action='store_true', help='about fifty checksums instead of four, for jobs with "checksums"')
    s.add_parser('send').add_argument('file')
    q = s.add_parser('show'); q.add_argument('run', type=Path); q.add_argument('job', nargs='?')
    q = s.add_parser('compare'); q.add_argument('a', type=Path); q.add_argument('b', type=Path)
    a = p.parse_args(); read = lambda f: json.loads(Path(f).read_text())
    if a.do == 'setup': setup(); print(f'ready: {HOME}')
    elif a.do == 'stop':
        if CONFIG.exists(): (CONFIG / 'stop').touch(); time.sleep(1.5)
        kill()
    elif a.do in ('run', 'live'):
        folder = folder_for(Path(a.file).stem); print(folder, flush=True); live = a.do == 'live'
        res = play(read(a.file), mods=a.mod, window=not a.headless if live else a.window, live=live, lean=live or not a.full, all_systems=not live and a.all_systems, echo=True, folder=folder)
        sys.exit(any(r['end'] in ('error', 'crash') for r in res))
    elif a.do == 'send': sys.exit(any(r['end'] == 'error' for r in send(read(a.file), echo=True)))
    elif a.do == 'show': show(a.run, a.job)
    elif a.do == 'compare': sys.exit(not compare(a.a, a.b))
    elif a.do == 'catalog':
        held, folder = lock(), folder_for('catalog')
        launch({'lean': True, 'catalog': True, 'runs': []}, a.mod, False, folder)
        try:
            end = time.time() + SILENT
            while not (CONFIG / 'catalog.json').exists():
                if time.time() > end or (CONFIG / 'fatal.txt').exists(): raise Mistake('no catalog came: see ' + str(folder / 'game.txt'))
                time.sleep(.5)
            time.sleep(1); data = read(CONFIG / 'catalog.json')
        finally: kill(); held.close()
        for k, l in data.items(): print(f'{k}:', *(f'  {n}' for n in l if a.word.lower() in n.lower()), sep='\n')


if __name__ == '__main__':
    try: main()
    except (Mistake, ValueError, FileNotFoundError) as e: sys.exit(f'bench: {e}')
