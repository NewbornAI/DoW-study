#!/usr/bin/env python3
"""Test bench for Dawn of War IV: AI matches and hand-made scenarios, without a window and faster than real time, or live in an open game.

  bench.py setup [--graphics]       get ready for this computer: find Steam and the game, build the plugin, make a private copy of the game, measure
                                    how much memory a game takes (again after every update of the game; --graphics: measure that too, opens a window)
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
HOME = Path(os.environ.get('DOW4_BENCH_HOME', Path.home() / '.cache/dow4-test-bench')).resolve()   # the private copy: about 1 GB
MACHINE = HOME / 'machine.json'                                                                     # what setup found out about this computer
GAME, PREFIX = HOME / 'game/DawnOfWar4', HOME / 'compat'
CONFIG, PLUGINS = GAME / 'BepInEx/config/TestBench', GAME / 'BepInEx/plugins'
DLL, RUNS = HERE / 'plugin/bin/Release/net6.0/TestBench.dll', HERE / 'runs'
APP, BUILD = '2272360', '27447005'
SILENT = 240                    # seconds without a sign of life before a game is given up

FACTIONS = {'spm': 'SpaceMarine', 'ork': 'Ork', 'nec': 'Necron', 'adm': 'AdeptusMechanicus'}
ORDERS = {'move', 'attack-move', 'attack', 'stop', 'retreat', 'capture', 'ability'}
JOB = {'id', 'map', 'seed', 'seeds', 'slots', 'seconds', 'log', 'checksums', 'speed', 'reload', 'origin', 'units', 'structures', 'walls', 'orders', 'reveal', 'until', 'about'}
UNIT = {'name', 'unit', 'slot', 'at', 'facing', 'health', 'upgrades', 'count', 'spacing'}
ORDER = {'at', 'every', 'when', 'below', 'who', 'do', 'target', 'to', 'ability', 'queue'}


class Mistake(Exception): pass


# ---------- this computer ----------

def vdf(path, key):
    """All values of a key in one of Steam's text files."""
    return re.findall(rf'"{key}"\s+"([^"]*)"', path.read_text(errors='replace')) if path.is_file() else []


def tool(libraries, app):
    """The folder of something Steam installed, by its number."""
    for l in libraries:
        for d in vdf(l / f'appmanifest_{app}.acf', 'installdir'):
            if (l / 'common' / d).is_dir(): return l / 'common' / d


def find(old=None):
    """Where things are here. A variable of the environment comes first, then what machine.json says and still exists, then a search."""
    old, home = old or {}, Path.home()
    def known(name, var):
        if os.environ.get(var): return Path(os.environ[var]).expanduser().resolve()
        return Path(old[name]) if old.get(name) and Path(old[name]).exists() else None
    steam = known('steam', 'STEAM_DIR') or next((p.resolve() for p in (home / d for d in ('.local/share/Steam', '.steam/root', '.steam/steam', '.steam/debian-installation')) if (p / 'steamapps').is_dir()), home / '.local/share/Steam')
    libraries = list(dict.fromkeys([steam / 'steamapps', *(Path(p) / 'steamapps' for p in vdf(steam / 'steamapps/libraryfolders.vdf', 'path'))]))
    game = known('game', 'DOW4_DIR') or (tool(libraries, APP) or steam / 'steamapps/common/DawnOfWar4') / 'DawnOfWar4'
    proton = known('proton', 'DOW4_PROTON')
    if not proton:
        have = [p for d in (*(l / 'common' for l in libraries), steam / 'compatibilitytools.d') for p in d.glob('*Proton*/proton')]
        proton = max(have, key=lambda p: ('Experimental' in p.parent.name, p.stat().st_mtime), default=steam / 'steamapps/common/Proton - Experimental/proton')
    runtime = known('runtime', 'DOW4_RUNTIME')
    if not runtime:                                      # each Proton names the runtime it needs
        need = vdf(proton.parent / 'toolmanifest.vdf', 'require_tool_appid')
        runtime = (need and tool(libraries, need[0]) or steam / 'steamapps/common/SteamLinuxRuntime_4') / '_v2-entry-point'
    dotnet = known('dotnet', 'DOTNET') or next((Path(p) for p in (shutil.which('dotnet'), home / '.dotnet/dotnet', '/usr/share/dotnet/dotnet', '/usr/lib/dotnet/dotnet') if p and Path(p).exists()), Path('dotnet'))
    total = memory('MemTotal')
    return {'steam': str(steam), 'game': str(game), 'proton': str(proton), 'runtime': str(runtime), 'dotnet': str(dotnet),
            'reserveGb': old.get('reserveGb', round(min(4, max(2, total * .08)), 1)),                    # left to everything else
            'needGb': {'lean': 7, 'full': 9, 'graphics': 9, **old.get('needGb', {})}}                   # one game; setup measures it


def memory(what='MemAvailable'):
    return int(re.search(rf'{what}:\s+(\d+)', Path('/proc/meminfo').read_text())[1]) / 2**20


def use(machine):
    global THIS, STEAM, PROGRAM, ROOT, APPS, PROTON, RUNTIME
    THIS, STEAM, PROGRAM = machine, Path(machine['steam']), Path(machine['game'])      # PROGRAM: the folder with DawnOfWar4.exe
    ROOT, PROTON, RUNTIME = PROGRAM.parent, Path(machine['proton']), Path(machine['runtime'])   # ROOT: the one around it, with the game's data
    APPS = ROOT.parent.parent if ROOT.parent.name == 'common' else STEAM / 'steamapps'    # the library with the game also has its Wine prefix


use(find(json.loads(MACHINE.read_text()) if MACHINE.exists() else None))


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
    try: b = subprocess.run([THIS['dotnet'], 'build', '-c', 'Release', str(HERE / 'plugin/TestBench.csproj'), '-v', 'q', '-nologo', f'-p:GameDir={PROGRAM}'], capture_output=True, text=True)
    except FileNotFoundError: raise Mistake('no .NET SDK found: install version 8, or set DOTNET to the dotnet program')
    if b.returncode: raise Mistake('the plugin does not build:\n' + '\n'.join(sorted({l for l in b.stdout.splitlines() if 'error' in l})[:20]) or b.stderr[:2000])


def setup(graphics=False):
    """Finds out what this computer has, makes the copy, and plays one short fight to measure it."""
    held = lock()
    try:
        if pids(): raise Mistake('the copy is running: bench.py stop')
        use(find(THIS))
        for k in ('steam', 'game', 'proton', 'runtime', 'dotnet'): print(f'{k:8} {THIS[k]}')
        if not (PROGRAM / 'DawnOfWar4.exe').exists(): raise Mistake(f'the game is not in {PROGRAM}: set DOW4_DIR to the folder with DawnOfWar4.exe')
        for p, var in ((PROTON, 'DOW4_PROTON'), (RUNTIME, 'DOW4_RUNTIME')):
            if not p.exists(): raise Mistake(f'{p} is not there: install it in Steam (Library, Tools), or set {var}')
        if not (PROGRAM / 'BepInEx/interop').is_dir(): raise Mistake(f'{PROGRAM} has no BepInEx/interop: install BepInEx and start the game once')
        if not (APPS / 'compatdata' / APP).is_dir(): raise Mistake(f'{APPS}/compatdata/{APP} is not there: start the game once through Steam')
        now = vdf(APPS / f'appmanifest_{APP}.acf', 'buildid')
        if now and now[0] != BUILD: print(f'careful: the game is build {now[0]}, this bench was made for {BUILD} and may refuse to start')
        build(); copy_game()
        save()
    finally: held.close()
    print(f'copy     {HOME}')
    for mode in ('lean', 'graphics') if graphics else ('lean',): measure(mode)
    save(); need = THIS['needGb']
    print(f"memory   {memory('MemTotal'):.0f} GB in all; a game takes {need['lean']:g} GB, {need['full']:g} with --full, {need['graphics']:g} with graphics; {THIS['reserveGb']:g} GB stay free for the rest")
    if (most := memory('MemTotal') - THIS['reserveGb']) < need['graphics']: print(f'careful: with {most:.0f} GB at most for a game, this computer is too small for graphics')


def save():
    HOME.mkdir(parents=True, exist_ok=True); MACHINE.write_text(json.dumps(THIS, indent=1) + '\n')


def measure(mode):
    """Plays the duel example. What the game held at most, and a tenth more, is what a start asks for from now on."""
    job = json.loads((HERE / 'scenarios/duel.json').read_text())
    r = play({**job, 'seeds': [1], 'speed': 0}, label=f'setup-{mode}', window=mode == 'graphics')[0]
    if r['end'] in ('error', 'crash'): raise Mistake(f"the test fight failed ({r['end']}): see {Path(r['log']).parent}")
    THIS['needGb'][mode] = math.ceil(seen()['peakGb'] * 11) / 10
    if mode == 'lean': THIS['needGb']['full'] = max(THIS['needGb']['full'], THIS['needGb']['lean'] + 2)
    print(f"test     {mode}: played, {seen()['peakGb']:.1f} GB at most")


def copy_game():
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


def kill(now=False):
    for sig, wait in ((signal.SIGTERM, 10), (signal.SIGKILL, 10))[now:]:
        for p in pids():
            try: os.kill(p, sig)
            except ProcessLookupError: pass
        end = time.time() + wait
        while time.time() < end and pids(): time.sleep(.3)


def holds(ids):
    """What these processes hold, in memory and in swap, in GB. Without the files they have open: the system can drop those."""
    kb = 0
    for p in ids:
        try: kb += sum(int(n) for n in re.findall(r'^(?:RssAnon|RssShmem|VmSwap):\s+(\d+)', Path(f'/proc/{p}/status').read_text(), re.M))
        except OSError: pass
    return kb / 2**20


def watch(floor):
    """Runs beside each game, as a process of its own, because "live" leaves the game open and ends. When memory runs out, Linux often doesn't close anything: the whole computer freezes.
    So the game is closed before that, whoever took the memory. Notes the most it held in memory.json."""
    start, ids, peak, at = time.time(), [], 0, 0
    def note(**more): new = CONFIG / 'memory.new'; new.write_text(json.dumps({'peakGb': round(peak, 2), **more})); new.replace(CONFIG / 'memory.json')
    while True:
        if time.time() >= at:
            at, before = time.time() + 2, ids; ids = pids()
            if not ids and (before or time.time() - start > 60): return
            if (h := holds(ids)) > peak: peak = h; note()
        if (free := memory()) < floor:
            peak = max(peak, holds(ids)); note(low=round(free, 1)); kill(now=True); return
        time.sleep(.25)


def seen():
    p = CONFIG / 'memory.json'; return json.loads(p.read_text()) if p.exists() else {'peakGb': 0}


def trouble():
    """Nothing to try again: the plugin failed, or the watcher closed the game."""
    if (CONFIG / 'fatal.txt').exists(): raise Mistake('the plugin failed:\n' + (CONFIG / 'fatal.txt').read_text()[:3000])
    if 'low' in (m := seen()): raise Mistake(f"closed the game before the computer froze: only {m['low']} GB of memory were left, the game held {m['peakGb']:.1f} GB. Close other programs, or play fewer or shorter jobs")


def launch(run, mods, window, folder):
    if not GAME.exists(): raise Mistake('no copy of the game yet: bench.py setup')
    if not DLL.exists(): build()
    if (GAME / 'GameAssembly.dll').stat().st_size != (PROGRAM / 'GameAssembly.dll').stat().st_size: raise Mistake('the game was updated: bench.py setup')
    if subprocess.run(['pgrep', '-x', 'steam'], capture_output=True).returncode: raise Mistake('Steam is not running')
    free, need, rest = memory(), THIS['needGb']['graphics' if window else 'lean' if run['lean'] else 'full'], THIS['reserveGb']
    if free < need + rest: raise Mistake(f'only {free:.1f} GB of memory free: a game takes {need:g} GB, and {rest:g} GB should stay free (to change that: {MACHINE})')
    shutil.rmtree(CONFIG, ignore_errors=True); CONFIG.mkdir(parents=True)
    shutil.rmtree(PLUGINS); PLUGINS.mkdir(); shutil.copy2(DLL, PLUGINS)
    for m in map(Path, mods or []):
        if not m.exists(): raise Mistake(f'{m} is not there')
        if m.is_dir(): shutil.copytree(m, PLUGINS / m.resolve().name)
        else: shutil.copy2(m, CONFIG.parent if m.suffix == '.cfg' else PLUGINS)
    (CONFIG / 'run.json').write_text(json.dumps(run))
    env = {k: v for k, v in os.environ.items() if not k.startswith(('LD_', 'PYTHON'))}
    env.update(SteamAppId=APP, SteamGameId=APP, WINEDLLOVERRIDES='winhttp=n,b', STEAM_COMPAT_APP_ID=APP, STEAM_COMPAT_PROTON='1', STEAM_COMPAT_CLIENT_INSTALL_PATH=str(STEAM),
               STEAM_COMPAT_DATA_PATH=str(PREFIX), STEAM_COMPAT_INSTALL_PATH=str(HOME / 'game'), STEAM_COMPAT_LIBRARY_PATHS=str(APPS), STEAM_COMPAT_MOUNTS=f'{PROTON.parent}:{ROOT}:{HERE}:{HOME}',
               STEAM_COMPAT_TOOL_PATHS=f'{PROTON.parent}:{RUNTIME.parent}', STEAM_COMPAT_SHADER_PATH=str(APPS / 'shadercache' / APP))
    args = ([] if window else ['-batchmode', '-nographics']) + ['-logFile', f'Z:{folder}/game.txt']
    quiet = dict(stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True)
    game = subprocess.Popen([RUNTIME, '--verb=waitforexitandrun', '--', PROTON, 'waitforexitandrun', GAME / 'DawnOfWar4.exe', *args], env=env, cwd=GAME, **quiet)
    subprocess.Popen([sys.executable, Path(__file__).resolve(), 'watch', str(rest / 2)], **quiet)
    return game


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
        if got and len(got) < len(todo) and 'low' in seen(): return got, False       # it grew from job to job: a fresh one takes the rest
        trouble()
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
            if echo and todo: print('the game had grown too big: starting a fresh one' if 'low' in seen() else 'the game crashed or hung: starting it again', flush=True)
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
    s.add_parser('setup').add_argument('--graphics', action='store_true', help='measure a game with graphics too')
    s.add_parser('stop'); s.add_parser('watch').add_argument('floor', type=float)        # watch: started by launch(), not by hand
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
    if a.do == 'setup': setup(a.graphics); print('ready')
    elif a.do == 'watch': watch(a.floor)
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
                trouble()
                if time.time() > end: raise Mistake('no catalog came: see ' + str(folder / 'game.txt'))
                time.sleep(.5)
            time.sleep(1); data = read(CONFIG / 'catalog.json')
        finally: kill(); held.close()
        for k, l in data.items(): print(f'{k}:', *(f'  {n}' for n in l if a.word.lower() in n.lower()), sep='\n')


if __name__ == '__main__':
    try: main()
    except (Mistake, ValueError, FileNotFoundError) as e: sys.exit(f'bench: {e}')
