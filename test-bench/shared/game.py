#!/usr/bin/env python3
"""Private copies of Dawn of War IV, and games started in them: what every bench needs, whatever it plays.

  import game
  copy = game.Copy(folder)        # its home: game/ (mostly links) and compat/ (its Wine prefix)
  copy.make()                     # new links and settings; the game you play with is only read
  copy.start(args, notes)         # through Proton; a watcher closes it before memory runs out and writes what it held to the file notes
  copy.pids(); copy.kill()

Where Steam, the game and the rest are on this computer: game.THIS, found at the import. ./bench.py setup, one folder up, measures the memory and saves it all.
Needs Linux, Steam running, and the game with BepInEx."""
import fcntl, json, os, re, shutil, signal, subprocess, sys, time
from pathlib import Path

MACHINE = Path(os.environ.get('DOW4_BENCH_HOME', Path.home() / '.cache/dow4-test-bench')).resolve() / 'machine.json'      # one for all benches
APP, BUILD = '2272360', '27447005'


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

def enough(mode):
    """Is there room for one more game? Otherwise a Mistake that says what is missing. mode: lean, full or graphics."""
    free, need, rest = memory(), THIS['needGb'][mode], THIS['reserveGb']
    if free < need + rest: raise Mistake(f'only {free:.1f} GB of memory free: a game takes {need:g} GB, and {rest:g} GB should stay free (to change that: {MACHINE})')


def save():
    MACHINE.parent.mkdir(parents=True, exist_ok=True); MACHINE.write_text(json.dumps(THIS, indent=1) + '\n')


def build_number():
    """Steam's number of the installed game, or None."""
    return next(iter(vdf(APPS / f'appmanifest_{APP}.acf', 'buildid')), None)


def check():
    """What has to be there before a copy can be made."""
    if not (PROGRAM / 'DawnOfWar4.exe').exists(): raise Mistake(f'the game is not in {PROGRAM}: set DOW4_DIR to the folder with DawnOfWar4.exe')
    for p, var in ((PROTON, 'DOW4_PROTON'), (RUNTIME, 'DOW4_RUNTIME')):
        if not p.exists(): raise Mistake(f'{p} is not there: install it in Steam (Library, Tools), or set {var}')
    if not (PROGRAM / 'BepInEx/interop').is_dir(): raise Mistake(f'{PROGRAM} has no BepInEx/interop: install BepInEx and start the game once')
    if not (APPS / 'compatdata' / APP).is_dir(): raise Mistake(f'{APPS}/compatdata/{APP} is not there: start the game once through Steam')


def compile(project):
    """Builds a plugin against the installed game."""
    try: b = subprocess.run([THIS['dotnet'], 'build', '-c', 'Release', str(project), '-v', 'q', '-nologo', f'-p:GameDir={PROGRAM}'], capture_output=True, text=True)
    except FileNotFoundError: raise Mistake('no .NET SDK found: install version 8, or set DOTNET to the dotnet program')
    if b.returncode: raise Mistake('the plugin does not build:\n' + ('\n'.join(sorted({l for l in b.stdout.splitlines() if 'error' in l})[:20]) or b.stderr[:2000]))


# ---------- a copy of the game ----------

def end(pids, now=False):
    """Ends the processes that pids() names: asks first, unless now."""
    for sig, wait in ((signal.SIGTERM, 10), (signal.SIGKILL, 10))[now:]:
        for p in pids():
            try: os.kill(p, sig)
            except ProcessLookupError: pass
        until = time.time() + wait
        while time.time() < until and pids(): time.sleep(.3)

class Copy:
    def __init__(self, home):
        self.home = Path(home).resolve(); self.program, self.prefix = self.home / 'game/DawnOfWar4', self.home / 'compat'
        self.bepinex = self.program / 'BepInEx'

    def make(self):
        """Links to the large files. Program files are hard links, for a program finds its folder from its own path; what is written to is a real copy. No plugins: a bench puts in its own."""
        shutil.rmtree(self.home / 'game', ignore_errors=True); self.program.mkdir(parents=True)
        for p in ROOT.iterdir():
            if p != PROGRAM: (self.home / 'game' / p.name).symlink_to(p)
        for p in PROGRAM.iterdir():
            t = self.program / p.name
            if p.name == 'BepInEx':
                for d in ('core', 'interop', 'unity-libs', 'cache', 'patchers'):
                    if (p / d).is_dir(): shutil.copytree(p / d, t / d)
                (t / 'config').mkdir(parents=True); [shutil.copy2(c, t / 'config') for c in (p / 'config').glob('*.cfg')]    # settings only: some plugins leave gigabytes there
            elif p.name == 'doorstop_config.ini': shutil.copy2(p, t)
            elif p.is_dir(): t.symlink_to(p)
            else:
                try: os.link(p, t)
                except OSError: shutil.copy2(p, t)       # another disk
        (self.bepinex / 'plugins').mkdir()
        cfg = self.bepinex / 'config/BepInEx.cfg'        # no console window over whatever you are doing
        if cfg.exists(): cfg.write_text(re.sub(r'(\[Logging\.Console\][^\[]*?^Enabled = )\w+', r'\1false', cfg.read_text(), flags=re.M))
        if not self.prefix.exists(): shutil.copytree(APPS / 'compatdata' / APP, self.prefix, symlinks=True)

    def old(self):
        """Was the game updated since this copy was made?"""
        return (self.program / 'GameAssembly.dll').stat().st_size != (PROGRAM / 'GameAssembly.dll').stat().st_size

    def start(self, args, notes):
        """The game, and beside it the watcher."""
        env = {k: v for k, v in os.environ.items() if not k.startswith(('LD_', 'PYTHON'))}
        env.update(SteamAppId=APP, SteamGameId=APP, WINEDLLOVERRIDES='winhttp=n,b', STEAM_COMPAT_APP_ID=APP, STEAM_COMPAT_PROTON='1', STEAM_COMPAT_CLIENT_INSTALL_PATH=str(STEAM),
                   STEAM_COMPAT_DATA_PATH=str(self.prefix), STEAM_COMPAT_INSTALL_PATH=str(self.home / 'game'), STEAM_COMPAT_LIBRARY_PATHS=str(APPS), STEAM_COMPAT_MOUNTS=f'{PROTON.parent}:{ROOT}:{self.home}',
                   STEAM_COMPAT_TOOL_PATHS=f'{PROTON.parent}:{RUNTIME.parent}', STEAM_COMPAT_SHADER_PATH=str(APPS / 'shadercache' / APP), DXVK_STATE_CACHE_PATH=str(self.prefix), DXVK_LOG_LEVEL='none', VKD3D_DEBUG='none')
        quiet = dict(stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True)
        g = subprocess.Popen([RUNTIME, '--verb=waitforexitandrun', '--', PROTON, 'waitforexitandrun', self.program / 'DawnOfWar4.exe', *args], env=env, cwd=self.program, **quiet)
        subprocess.Popen([sys.executable, Path(__file__).resolve(), 'watch', self.home, notes, str(THIS['reserveGb'] / 2)], **quiet)
        return g

    def pids(self):
        """Its processes, told from your own game and from other copies by their Wine prefix."""
        r, want = [], {f'STEAM_COMPAT_DATA_PATH={self.prefix}'.encode(), f'WINEPREFIX={self.prefix}/pfx/'.encode()}   # Steam's launcher resets the first for the game itself
        for p in Path('/proc').iterdir():
            try:
                if p.name.isdigit() and int(p.name) != os.getpid() and want & set((p / 'environ').read_bytes().split(b'\0')): r.append(int(p.name))
            except OSError: pass
        return r

    def holds(self, ids=None):
        """What its processes hold, in memory and in swap, in GB. Without the files they have open: the system can drop those."""
        kb = 0
        for p in self.pids() if ids is None else ids:
            try: kb += sum(int(n) for n in re.findall(r'^(?:RssAnon|RssShmem|VmSwap):\s+(\d+)', Path(f'/proc/{p}/status').read_text(), re.M))
            except OSError: pass
        return kb / 2**20

    def kill(self, now=False):
        end(self.pids, now)

    def watch(self, notes, floor):
        """Runs beside each game, as a process of its own, because a bench may end before its game does. When memory runs out, Linux often doesn't close anything: the whole computer freezes.
        So the game is closed before that, whoever took the memory. With several games, one watcher at a time: closing one may be enough."""
        start, ids, peak, at = time.time(), [], 0, 0
        def note(**more):
            try: new = notes.with_suffix('.new'); new.write_text(json.dumps({'peakGb': round(peak, 2), **more})); new.replace(notes)
            except OSError: pass                         # the bench is clearing its folder
        while True:
            if time.time() >= at:
                at, before = time.time() + 2, ids; ids = self.pids()
                if not ids and (before or time.time() - start > 60): return
                if (h := self.holds(ids)) > peak: peak = h; note()
            if memory() < floor:
                MACHINE.parent.mkdir(parents=True, exist_ok=True)
                with open(MACHINE.with_name('watch.lock'), 'w') as turn:
                    fcntl.flock(turn, fcntl.LOCK_EX)
                    if (free := memory()) < floor: peak = max(peak, self.holds(ids)); note(low=round(free, 1)); self.kill(now=True); time.sleep(1); return
            time.sleep(.25)


def seen(notes):
    """What a watcher wrote: peakGb, and low (the memory that was left) if it closed the game."""
    return json.loads(notes.read_text()) if notes.exists() else {'peakGb': 0}


if __name__ == '__main__':
    if len(sys.argv) != 5 or sys.argv[1] != 'watch': sys.exit(__doc__)
    Copy(sys.argv[2]).watch(Path(sys.argv[3]), float(sys.argv[4]))
