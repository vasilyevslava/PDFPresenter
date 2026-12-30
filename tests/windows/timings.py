"""Summarize benchmark logs. All timings end at GdiFlush, not physical scan-out."""
import math
from pathlib import Path
import statistics
import sys

for variant in sys.argv[1:]:
    values = {}
    def add(name, value):
        values.setdefault(name, []).append(value)
    for path in sorted(Path(variant).glob('run*.log')):
        rows = [line.split() for line in path.read_text().splitlines()]
        assert rows[-1][1]=='finish', path
        def first(kind):
            return next(float(t) for t,k,_,_ in rows if k==kind)
        for k in ('window','document'):
            add(k,first(k))
        add('F5',first('screen')-first('start'))
        jumps = 0
        pending = None
        for t,k,page,w in rows:
            if k=='jump':
                assert not pending, path
                jumps += 1
                pending = page
                start = float(t)
            if k=='screen' and pending == page:
                group = '50' if jumps==1 else 'mixed' if jumps<=31 else 'repeat'
                add(group,float(t)-start)
                pending = None
        assert jumps==61 and not pending, path
        add('renders',sum(k=='begin' and int(p)>0 for t,k,p,w in rows))
    print(variant)
    for name,v in values.items():
        print(name,len(v),*(round(x,2) for x in (statistics.median(v),sorted(v)[math.ceil(.95*len(v))-1],max(v))),v if len(v)<=5 else '')
