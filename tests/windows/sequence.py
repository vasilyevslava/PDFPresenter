"""Summarize --sequence test logs, rejecting stale and out-of-order transitions."""
from pathlib import Path
import sys

for filename in sys.argv[1:]:
    path = Path(filename)
    pressed = {}
    seen = []
    latency = []
    finished = False
    for line in path.read_text().splitlines():
        t, event, page, width = line.split()
        t, page = float(t), int(page)
        if event == 'press':
            pressed[page] = t
        elif event == 'screen' and pressed:
            if page == (seen[-1] if seen else 1):
                continue
            if page not in pressed or (seen and page < seen[-1]):
                raise ValueError(f'{path}: unexpected page {page}')
            seen.append(page)
            latency.append(t - pressed[page])
        elif event == 'finish':
            finished = page == 20
    if not finished or list(pressed) != list(range(2, 21)) or not seen or seen[-1] != 20:
        raise ValueError(f'{path}: incomplete sequence')
    print(f'{path}: {len(seen)}/19, last {latency[-1]:.1f} ms, max {max(latency):.1f} ms')
