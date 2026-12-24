# Runs load_timer.wotmod under Python 2.7 against a small imitation of the game's mod loader.
# LOADER=path uses the game's own gui/mods/__init__.py instead of the imitation.
import logging, os, shutil, sys, tempfile, time, types, zipfile
root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
work = tempfile.mkdtemp()
os.chdir(work)
sys.dont_write_bytecode = True
sys.path.insert(0, work)
LOADER = '''
import importlib, ResMgr
_mods = {}
def init():
    global _mods
    _mods = _find()
    map(lambda mod: _callModMethod(mod, 'init'), _mods.itervalues())
def _callModMethod(mod, name, *args, **kwargs):
    try:
        return getattr(mod, name)(*args, **kwargs)
    except AttributeError:
        pass
def _find():
    result = {}
    for s in set(map(str.lower, ResMgr.openSection(__path__[0]).keys())):
        if s.startswith('mod_') and s.endswith('.pyc'):
            result['gui.mods.' + s[:-4]] = importlib.import_module('gui.mods.' + s[:-4])
    return result
'''


def module(name, **attrs):
    m = sys.modules[name] = types.ModuleType(name)
    m.__dict__.update(attrs)
    return m


callbacks = []
module('BigWorld', callback=lambda t, f: callbacks.append((t, f)))
module('ResMgr', openSection=lambda p: dict((n[:-3] + '.pyc' if n.endswith('.py') else n, 1) for n in os.listdir(p) if n != '__init__.py'))
module('constants', IS_DEVELOPMENT=False)
nop = lambda *a, **k: None
module('debug_utils', LOG_DEBUG=nop, LOG_ERROR=nop, LOG_CURRENT_EXCEPTION=nop, LOG_WARNING=nop)
module('shared_utils', forEach=lambda f, it: [f(x) for x in it] and None)
STATES = ['LOGIN', 'CONNECTED', 'SHOW_GUI', 'START_LOADING_SPACE', 'START_LOADING_VEHICLE', 'FINISH_LOADING_VEHICLE', 'FINISH_LOADING_SPACE', 'HANGAR_UI_READY', 'HANGAR_READY']


class S(object):
    pass


for i, n in enumerate(STATES):
    setattr(S, n, i)
S.COUNT = len(STATES)
seen = []


class StatisticsCollector(object):

    def noteHangarLoadingState(self, state, initialState=False, showSummaryNow=False):
        seen.append(state)


stats = module('helpers.statistics', HANGAR_LOADING_STATE=S, StatisticsCollector=StatisticsCollector)
module('helpers', statistics=stats)
os.makedirs('gui/mods')
open('gui/__init__.py', 'w').close()
code = open(os.environ['LOADER']).read() if os.environ.get('LOADER') else LOADER
open('gui/mods/__init__.py', 'w').write(code)
z = zipfile.ZipFile(os.path.join(root, 'load_timer.wotmod'))
assert all(i.compress_type == zipfile.ZIP_STORED for i in z.infolist())
for n in z.namelist():
    if n.endswith('.pyc'):
        open('gui/mods/' + os.path.basename(n), 'wb').write(z.read(n))
for i in range(40):
    open('gui/mods/mod_small%02d.py' % i, 'w').write('done = []\ndef init():\n    done.append(1)\n')
open('gui/mods/mod_slowload.py', 'w').write('import time\ntime.sleep(0.12)\n')
open('gui/mods/mod_slowinit.py', 'w').write('import time\ndef init():\n    time.sleep(0.08)\n')
open('gui/mods/mod_later.py', 'w').write('import time\ntime.sleep(0.05)\ndone = []\ndef init():\n    done.append(1)\n')
open('gui/mods/mod_broken.py', 'w').write('def init():\n    raise AttributeError("x")\n')
os.makedirs('mods/configs/load_timer')
open('mods/configs/load_timer/delay.txt', 'w').write('\xef\xbb\xbfmod_later\r\n')
RESULT = 'mods/configs/load_timer/last_start.txt'


def result():
    rows = {}
    for l in open(RESULT).read().splitlines():
        p = l.split('\t')
        if len(p) == 3:
            rows[p[0], p[2]] = float(p[1])
    return rows


def run_callbacks():
    todo, callbacks[:] = callbacks[:], []
    for t, f in todo:
        f()


import gui.mods
real_call, real_importlib = gui.mods._callModMethod, gui.mods.importlib
gui.mods.init()
assert not [k for k in result() if k[0] == 'early'] if os.path.exists(RESULT) else True
assert 'gui.mods.mod_later' not in sys.modules, 'delayed mod must wait'
run_callbacks()
assert gui.mods._callModMethod is real_call and gui.mods.importlib is real_importlib, 'loader restored'
r = result()
assert not [k for k in r if k[0] == 'early'], 'timer must be first: %r' % [k for k in r if k[0] == 'early']
assert r['mod', 'mod_slowload (load)'] >= 115 and r['mod', 'mod_slowinit (init)'] >= 75
assert all(sys.modules['gui.mods.mod_small%02d' % i].done == [1] for i in range(40)), 'every mod started exactly once'

c = StatisticsCollector()
log = logging.getLogger('gui.shared.personality')
log.setLevel(logging.INFO)
log.propagate = False
c.noteHangarLoadingState(S.LOGIN, True)
c.noteHangarLoadingState(S.CONNECTED)
time.sleep(0.03)
c.noteHangarLoadingState(S.SHOW_GUI)
log.info('%s elapsed time: %s sec', '__runUiLogging', 0.001)
log.info('%s elapsed time: %s sec', 'wrapper', 1.5)       # unhelpful name: label comes from the order
log.info('something else %s', 1)
c.noteHangarLoadingState(S.START_LOADING_SPACE)
c.noteHangarLoadingState(S.START_LOADING_VEHICLE)
time.sleep(0.06)
c.noteHangarLoadingState(S.FINISH_LOADING_SPACE)
c.noteHangarLoadingState(S.HANGAR_READY)
c.noteHangarLoadingState(S.HANGAR_UI_READY)
assert 'finished\t0' in open(RESULT).read(), 'tank is still loading'
c.noteHangarLoadingState(S.FINISH_LOADING_VEHICLE)
text = open(RESULT).read()
assert 'finished\t1' in text
assert len(seen) == 9, 'the original method still runs'
r = result()
assert r['step', 'Vehicles, crew and equipment from the server'] == 1500
assert r['stage', 'Server sends the account'] >= 28 and r['stage', '3D garage scene'] >= 55
for i in range(4):
    run_callbacks()
later = sys.modules['gui.mods.mod_later']
assert later.done == [1] and gui.mods._mods['gui.mods.mod_later'] is later
assert result()['delayed', 'mod_later'] >= 45
print open(RESULT).read()[:900]
print 'ALL OK'
os.chdir(root)
shutil.rmtree(work)
