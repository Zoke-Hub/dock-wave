"""Builds MAP.md from each code file's opening comment (what it holds, Needs:, Gives:). Run after changing a header:
python make_map.py"""
import os, re

HERE = os.path.dirname(os.path.abspath(__file__))
PARTS = [
    ('src/DockWave.Core', 'Core: the contracts the three parts are built against'),
    ('src/DockWave.Audio', 'Audio: hearing what plays'),
    ('src/DockWave.Render', 'Render: drawing the looks'),
    ('src/DockWave', 'App: the tray app, the taskbar and the windows'),
    ('tools', 'Tools: checks run by hand'),
]
CHANGES = [
    ('a bar look', 'src/DockWave.Render/LooksBars.cs'),
    ('a wave look or the rim', 'src/DockWave.Render/LooksWaves.cs'),
    ('the glass, beat pulses or a look\'s fade in and out', 'src/DockWave.Render/Looks.cs'),
    ('where the boxes go round the apps or the tray', 'src/DockWave/OverlayDock.cs'),
    ('the colours, their fade or the mood colours', 'src/DockWave/OverlayColours.cs (choices: Palette.cs, Cover.cs)'),
    ('which colours a cover gives', 'src/DockWave/Accents.cs (tests: tools/ColourCheck)'),
    ('when the looks show, hide or fade with the music', 'src/DockWave/Overlay.cs'),
    ('a menu item', 'src/DockWave/TrayApp.cs (its setting: Settings.cs)'),
    ('updates', 'src/DockWave/Updater.cs, TrayApp.Updates.cs; the setup file: setup/DockWave.iss'),
    ('which apps it listens to', 'src/DockWave.Audio/MusicApps.cs'),
    ('finding the taskbar or full screen', 'src/DockWave/TaskbarTracker.cs (the icons: IconGroupTracker.cs)'),
]

def header(path):
    text = []
    for line in open(path, encoding='utf-8-sig'):
        if not line.startswith('//'): break
        text.append(line[2:].strip())
    h = ' '.join(t for t in text if t)
    h = re.sub(r'^(Dock Wave ·|AudioProbe ·|RenderCheck:|ColourCheck:)\s*', '', h)
    holds = re.split(r'(?<=[.)])\s', h, 1)[0]
    needs = re.search(r'Needs:\s*(.*?)(?:\s*Gives:|$)', h)
    gives = re.search(r'Gives:?\s*(.*?)$', h)
    return holds, needs.group(1).rstrip('.') if needs else '', gives.group(1).rstrip('.') if gives else ''

out = ['# Dock Wave for Windows: the code map', '',
       'Built by `make_map.py` from each file\'s opening lines; run it again after changing them. To change something,',
       'open this map, then only the file it names and the files its "Needs" lists.', '',
       '## To change', '']
out += [f'- {what}: `{where}`' for what, where in CHANGES]
for folder, title in PARTS:
    out += ['', f'## {title}', '', '| File | Lines | Holds | Needs | Gives |', '|---|---|---|---|---|']
    base = os.path.join(HERE, folder)
    for root, dirs, files in os.walk(base):
        dirs[:] = [d for d in dirs if d not in ('bin', 'obj')]
        if folder == 'src/DockWave' and os.path.normpath(root) != os.path.normpath(base): continue
        for f in sorted(files):
            if not f.endswith('.cs'): continue
            p = os.path.join(root, f)
            n = sum(1 for _ in open(p, encoding='utf-8-sig'))
            holds, needs, gives = (s.replace('|', '/') for s in header(p))
            rel = os.path.relpath(p, base).replace('\\', '/')
            out.append(f'| {rel} | {n} | {holds} | {needs} | {gives} |')
open(os.path.join(HERE, 'MAP.md'), 'w', encoding='utf-8', newline='\n').write('\n'.join(out) + '\n')
print('MAP.md written')
