# Builds load_timer.wotmod. Must run with Python 2.7, the version inside the game.
import imp
import itertools
import marshal
import os
import string
import struct
import sys
import zipfile
assert sys.version_info[:2] == (2, 7)
here = os.path.dirname(os.path.abspath(__file__))


def first_name():
    # The game walks a Python 2.7 set of file names. A name whose hash ends in zeros sits in
    # slot 0, so it is imported first and can time the others. The low bits are the same on every platform.
    for chars in itertools.product(string.lowercase + string.digits, repeat=4):
        name = 'mod_load_timer_' + ''.join(chars)
        if hash(name + '.pyc') & 0xFFFF == 0:
            return name


name = first_name()
source = open(os.path.join(here, 'load_timer.py'), 'rb').read().replace('\r\n', '\n')
code = compile(source, 'scripts/client/gui/mods/%s.py' % name, 'exec')
pyc = imp.get_magic() + struct.pack('<I', 0) + marshal.dumps(code)
meta = '''<root>
\t<id>wot.loading.doctor.load_timer</id>
\t<version>1.0</version>
\t<name>WoT Load Timer</name>
\t<description>Measures what takes long on the way into the garage</description>
</root>
'''
out = os.path.join(here, '..', 'load_timer.wotmod')
z = zipfile.ZipFile(out, 'w', zipfile.ZIP_STORED)      # the game needs an uncompressed zip


def add(path, data):
    info = zipfile.ZipInfo(path, (2026, 1, 1, 0, 0, 0))
    info.external_attr = 0x10 if path.endswith('/') else 0x20
    z.writestr(info, data)


add('meta.xml', meta)
parts = 'res/scripts/client/gui/mods/'.split('/')[:-1]
for i in range(len(parts)):
    add('/'.join(parts[:i + 1]) + '/', '')
add('/'.join(parts) + '/' + name + '.pyc', pyc)
z.close()
print name, os.path.getsize(out)
