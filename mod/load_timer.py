# -*- coding: utf-8 -*-
# WoT Load Timer: measures, in milliseconds, what the game does on the way into the garage.
#  - import and init time of every other mod
#  - the game's own account steps and garage stages (the game announces these itself)
# Result: mods/configs/load_timer/last_start.txt in the game folder.
# Mods named in mods/configs/load_timer/delay.txt are loaded after the garage is ready.
# Everything runs inside try blocks: a game update may break the measuring, never the game.
import codecs
import importlib
import logging
import os
import sys
import time

VERSION = '1.0'
FOLDER = os.path.join('mods', 'configs', 'load_timer')
RESULT = os.path.join(FOLDER, 'last_start.txt')
DELAY = os.path.join(FOLDER, 'delay.txt')
PACKAGE = 'gui.mods.'
GIVE_UP_SEC = 20.0

_clock = time.clock if sys.platform == 'win32' else time.time   # clock() is the precise one on Windows

# in the order in which gui.shared.personality runs them
STEPS = (('__runUiLogging', 'UI logging'), ('__runItemsCacheSync', 'Vehicles, crew and equipment from the server'),
 ('__validateInventoryVehicles', 'Check vehicles'), ('__validateInventoryOutfit', 'Check camouflage'),
 ('__validateInventoryTankmen', 'Check crew'), ('__cacheVehicles', 'Prepare vehicle list'),
 ('__runQuestSync', 'Missions and events'), ('__runSettingsSync', 'Settings from the server'),
 ('__processEULA', 'License agreement'), ('__notifyOnSyncComplete', 'Tell the interface that data is ready'),
 ('__requestDossier', 'Request statistics'), ('__initializeHangarSpace', 'Start the 3D garage'),
 ('__initializeHangar', 'Start the garage interface'), ('__processWebCtrl', 'Clan and web services'),
 ('__processElen', 'Event boards'))

# name, first state, last state (names from helpers.statistics.HANGAR_LOADING_STATE)
STAGES = (('Connect to the server', 'LOGIN', 'CONNECTED'), ('Server sends the account', 'CONNECTED', 'SHOW_GUI'),
 ('3D garage scene', 'START_LOADING_SPACE', 'FINISH_LOADING_SPACE'),
 ('Your tank in the garage', 'START_LOADING_VEHICLE', 'FINISH_LOADING_VEHICLE'),
 ('Tutorial', 'START_LOADING_TUTORIAL', 'FINISH_LOADING_TUTORIAL'))


class Timer(object):

    def __init__(self):
        self.rows = []          # kind, name, ms
        self.states = {}
        self.stateOrder = []
        self.steps = 0
        self.finished = False
        self.delayNames = self.readDelay()
        self.delayed = []
        self.undo = []

    def readDelay(self):
        if not os.path.isfile(DELAY):
            return set()
        with codecs.open(DELAY, 'r', 'utf-8-sig') as f:
            return set(line.strip().lower() for line in f if line.strip().startswith('mod_'))

    def add(self, kind, name, ms):
        self.rows.append((kind, name, ms))

    def save(self):
        rows = list(self.rows)
        for name, first, last in STAGES:
            if first in self.states and last in self.states:
                rows.append(('stage', name, self.states[last] - self.states[first]))
        if self.finished and self.stateOrder:
            begin = self.states.get('LOGIN', self.states[self.stateOrder[0]])
            rows.append(('total', 'Login accepted until garage ready', max(self.states.values()) - begin))
        out = ['# WoT Load Timer %s, all times in ms, longest first' % VERSION, 'time\t%d' % int(time.time()), 'finished\t%d' % self.finished]
        if self.stateOrder:
            out.append('last\t%s' % self.stateOrder[-1])
        for kind, name, ms in sorted(rows, key=lambda r: -r[2]):
            out.append('%s\t%.1f\t%s' % (kind, ms, name))
        if not os.path.isdir(FOLDER):
            os.makedirs(FOLDER)
        with codecs.open(RESULT, 'w', 'utf-8') as f:
            f.write(u'\r\n'.join(line if isinstance(line, unicode) else line.decode('utf-8', 'replace') for line in out) + u'\r\n')

    # ---------------------------------------------------------- other mods
    def hookMods(self):
        mods = sys.modules['gui.mods']
        realCall = mods._callModMethod
        timer = self

        class Import(object):       # stands in for importlib inside gui.mods only

            def import_module(self, name, *args):
                short = name[len(PACKAGE):]
                if short in timer.delayNames and short != MY_NAME:
                    timer.delayed.append(name)
                    return Placeholder()
                start = _clock()
                try:
                    return importlib.import_module(name, *args)
                finally:
                    timer.add('mod', short + ' (load)', (_clock() - start) * 1000)

        def call(mod, method, *args, **kwargs):
            if method != 'init' or not hasattr(mod, 'init') or getattr(mod, '__name__', '') == __name__:
                return realCall(mod, method, *args, **kwargs)
            start = _clock()
            try:
                return realCall(mod, method, *args, **kwargs)
            finally:
                timer.add('mod', getattr(mod, '__name__', '?').replace(PACKAGE, '') + ' (init)', (_clock() - start) * 1000)

        for name in sorted(sys.modules):
            if name.startswith(PACKAGE + 'mod_') and sys.modules[name] is not None and name != __name__:
                self.add('early', name[len(PACKAGE):], 0.0)     # loaded before this one, so not measured
        realImportlib = mods.importlib
        mods.importlib = Import()
        mods._callModMethod = call

        def undo():
            mods.importlib = realImportlib
            mods._callModMethod = realCall

        self.undo.append(undo)

    def modsDone(self):
        while self.undo:
            self.undo.pop()()
        self.save()

    def loadDelayed(self):
        if not self.delayed:
            return
        name = self.delayed.pop(0)
        start = _clock()
        try:
            mod = importlib.import_module(name)
            mods = sys.modules['gui.mods']
            mods._mods[name] = mod
            mods._callModMethod(mod, 'init')
        except Exception:
            logging.getLogger(__name__).exception('delayed mod failed: %s', name)
        self.add('delayed', name[len(PACKAGE):], (_clock() - start) * 1000)
        self.save()
        BigWorld.callback(0.5, guarded(self.loadDelayed))   # one at a time, so the garage stays usable

    # ---------------------------------------------------------- the game itself
    def onStep(self, name, seconds):
        index, self.steps = self.steps, self.steps + 1
        label = dict(STEPS).get(name)
        if label is None:
            label = STEPS[index][1] if index < len(STEPS) else name
        self.add('step', label, seconds * 1000)
        self.save()

    def onState(self, state, restart):
        if self.finished:
            return
        if restart:
            self.states.clear()
            del self.stateOrder[:]
        if state in self.states:
            return
        self.states[state] = _clock() * 1000
        self.stateOrder.append(state)
        s = self.states
        tank = 'FINISH_LOADING_VEHICLE' in s or 'START_LOADING_VEHICLE' not in s
        if state == 'HANGAR_READY':
            BigWorld.callback(GIVE_UP_SEC, guarded(self.finish))    # in case a later signal never comes
        if 'HANGAR_READY' in s and 'HANGAR_UI_READY' in s and tank:
            self.finish()
        self.save()

    def finish(self):
        if self.finished:
            return
        self.finished = True
        self.save()
        BigWorld.callback(1.0, guarded(self.loadDelayed))


class Placeholder(object):
    pass


def guarded(func):

    def wrapper(*args):
        try:
            return func(*args)
        except Exception:
            logging.getLogger(__name__).exception('load timer')

    return wrapper


class StepHandler(logging.Handler):
    # The game logs "<step> elapsed time: <n> sec" itself; this only listens.

    def emit(self, record):
        try:
            if 'elapsed time' in str(record.msg) and isinstance(record.args, tuple) and len(record.args) == 2 and not g_timer.finished:
                g_timer.onStep(str(record.args[0]), float(record.args[1]))
        except Exception:
            pass


def hookGame():
    from helpers import statistics
    names = dict((v, k) for k, v in vars(statistics.HANGAR_LOADING_STATE).iteritems() if isinstance(v, int) and k != 'COUNT')
    cls = statistics.StatisticsCollector
    real = cls.noteHangarLoadingState

    def note(self, state, *args, **kwargs):
        result = real(self, state, *args, **kwargs)
        guarded(g_timer.onState)(names.get(state, str(state)), bool(args and args[0] or kwargs.get('initialState')))
        return result

    cls.noteHangarLoadingState = note
    logging.getLogger('gui.shared.personality').addHandler(StepHandler())


MY_NAME = __name__.split('.')[-1]
g_timer = None
try:
    import BigWorld
    g_timer = Timer()
    BigWorld.callback(0.0, guarded(g_timer.modsDone))   # first frame after all mods are loaded
    g_timer.hookMods()
    hookGame()
except Exception:
    logging.getLogger(__name__).exception('load timer could not start')
