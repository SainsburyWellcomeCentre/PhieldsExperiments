"""Compares two pose logs of the same run, as WritePoseLog writes them: head, tail, heading, length, height.

Usage: python pose_compare.py <first.csv> <second.csv> [name of first] [name of second] [--csv <table.csv>]

With --csv the table is also written to a file, one line per measure.

Each log is scored on its own, on the frames in which the track is followed, and the two are then compared
frame by frame on the tracks both hold a pose for. The direction and speed an animal moves at are taken
from where its track is five frames before and after, in the second log, so neither pose filter judges itself.

  With a pose        The share of followed frames that have a head and a tail.
  Head leads         Of the frames in which the animal moves faster than 150 mm/s, the share with the head
                     in front.
  Swaps per minute   Times head and tail change places from one frame to the next, per minute of pose.
  Turning over 20    The share of frames with a turn rate above 20 rad/s, which no mouse does.
  Head jitter        How much the head moves from frame to frame beyond its steady motion, for an animal
                     slower than 50 mm/s: the median second difference, in mm.
  Length, height     The median and the range of the middle half.
"""
import csv, math, sys, collections

FAST, SLOW, SPAN = 150.0, 50.0, 5


def number(text):
    try:
        return float(text)
    except ValueError:
        return float('nan')


def load(path):
    tracks = collections.defaultdict(dict)
    for r in csv.DictReader(open(path)):
        if r['Track'] == '-1':
            continue
        row = {k: number(r[k]) for k in ('Seconds', 'X', 'Y', 'HeadX', 'HeadY', 'TailX', 'TailY', 'AngularVelocity', 'BodyLength', 'Height')}
        row['State'] = r['State']
        tracks[int(r['Track'])][int(r['Frame'])] = row
    return tracks


def quantile(values, q):
    s = sorted(values)
    return s[int(q * (len(s) - 1))] if s else float('nan')


def motion(reference, track, frame):
    """The direction and speed of a track about a frame, from its positions SPAN frames either side."""
    rows = reference.get(track, {})
    a, b = rows.get(frame - SPAN), rows.get(frame + SPAN)
    if a is None or b is None or a['State'] != 'Tracked' or b['State'] != 'Tracked':
        return None
    dt = b['Seconds'] - a['Seconds']
    if not dt > 0:
        return None
    dx, dy = b['X'] - a['X'], b['Y'] - a['Y']
    return math.atan2(dy, dx), math.hypot(dx, dy) / dt


def score(tracks, reference):
    followed = posed = fast = leads = swaps = spinning = 0
    seconds = 0.0
    lengths, heights, jitter = [], [], []
    for track, rows in tracks.items():
        for frame in sorted(rows):
            r = rows[frame]
            if r['State'] != 'Tracked':
                continue
            followed += 1
            if not math.isnan(r['Height']):
                heights.append(r['Height'])
            if math.isnan(r['HeadX']):
                continue
            posed += 1
            lengths.append(r['BodyLength'])
            if abs(r['AngularVelocity']) > 20:
                spinning += 1
            moving = motion(reference, track, frame)
            axis = math.atan2(r['HeadY'] - r['TailY'], r['HeadX'] - r['TailX'])
            if moving and moving[1] > FAST:
                fast += 1
                if math.cos(moving[0] - axis) > 0:
                    leads += 1
            p = rows.get(frame - 1)
            if p is None or p['State'] != 'Tracked' or math.isnan(p['HeadX']):
                continue
            seconds += r['Seconds'] - p['Seconds']
            if math.cos(axis - math.atan2(p['HeadY'] - p['TailY'], p['HeadX'] - p['TailX'])) < -0.5:
                swaps += 1
            q = rows.get(frame - 2)
            if q is not None and q['State'] == 'Tracked' and not math.isnan(q['HeadX']) and moving and moving[1] < SLOW:
                jitter.append(math.hypot(r['HeadX'] - 2 * p['HeadX'] + q['HeadX'], r['HeadY'] - 2 * p['HeadY'] + q['HeadY']))
    return collections.OrderedDict([
        ('Followed frames', '%d' % followed),
        ('With a pose', '%.1f%%' % (100.0 * posed / max(followed, 1))),
        ('Head leads when moving fast', '%.1f%% of %d' % (100.0 * leads / max(fast, 1), fast)),
        ('Swaps of head and tail per minute', '%.1f' % (60.0 * swaps / seconds if seconds > 0 else float('nan'))),
        ('Turning over 20 rad/s', '%.2f%%' % (100.0 * spinning / max(posed, 1))),
        ('Head jitter when slow (mm)', '%.2f' % quantile(jitter, 0.5)),
        ('Body length (mm)', '%.0f, middle half %.0f to %.0f' % (quantile(lengths, 0.5), quantile(lengths, 0.25), quantile(lengths, 0.75))),
        ('Height (mm)', '%.1f, middle half %.1f to %.1f' % (quantile(heights, 0.5), quantile(heights, 0.25), quantile(heights, 0.75)) if heights else 'none'),
    ])


def between(first, second):
    heads, tails, centres, axes = [], [], [], []
    opposite = both = 0
    for track, rows in first.items():
        other = second.get(track, {})
        for frame, a in rows.items():
            b = other.get(frame)
            if b is None or a['State'] != 'Tracked' or b['State'] != 'Tracked' or math.isnan(a['HeadX']) or math.isnan(b['HeadX']):
                continue
            both += 1
            ta = math.atan2(a['HeadY'] - a['TailY'], a['HeadX'] - a['TailX'])
            tb = math.atan2(b['HeadY'] - b['TailY'], b['HeadX'] - b['TailX'])
            centres.append(math.hypot(a['X'] - b['X'], a['Y'] - b['Y']))
            axes.append(abs(math.remainder(ta - tb, math.pi)) * 180 / math.pi)
            if math.cos(ta - tb) < 0:
                opposite += 1
                continue
            heads.append(math.hypot(a['HeadX'] - b['HeadX'], a['HeadY'] - b['HeadY']))
            tails.append(math.hypot(a['TailX'] - b['TailX'], a['TailY'] - b['TailY']))
    return collections.OrderedDict([
        ('Frames both have a pose for', '%d' % both),
        ('Head and tail the other way round', '%.1f%%' % (100.0 * opposite / max(both, 1))),
        ('Axes apart (degrees)', 'median %.1f, 95%% under %.1f' % (quantile(axes, 0.5), quantile(axes, 0.95))),
        ('Heads apart, same way round (mm)', 'median %.1f, 95%% under %.1f' % (quantile(heads, 0.5), quantile(heads, 0.95))),
        ('Tails apart, same way round (mm)', 'median %.1f, 95%% under %.1f' % (quantile(tails, 0.5), quantile(tails, 0.95))),
        ('Centroids apart (mm)', 'median %.1f, 95%% under %.1f' % (quantile(centres, 0.5), quantile(centres, 0.95))),
    ])


def main():
    table = None
    if '--csv' in sys.argv:
        at = sys.argv.index('--csv')
        table = sys.argv[at + 1]
        del sys.argv[at:at + 2]
    first, second = load(sys.argv[1]), load(sys.argv[2])
    names = (sys.argv[3] if len(sys.argv) > 3 else 'first', sys.argv[4] if len(sys.argv) > 4 else 'second')
    a, b = score(first, second), score(second, second)
    width = max(len(k) for k in a)
    print('%-*s  %-34s  %s' % (width, '', names[0], names[1]))
    for key in a:
        print('%-*s  %-34s  %s' % (width, key, a[key], b[key]))
    print()
    apart = between(first, second)
    for key, value in apart.items():
        print('%-*s  %s' % (width, key, value))
    if table:
        with open(table, 'w', newline='') as stream:
            writer = csv.writer(stream)
            writer.writerow(['Measure', names[0], names[1]])
            for key in a:
                writer.writerow([key, a[key], b[key]])
            for key, value in apart.items():
                writer.writerow([key, value, ''])


if __name__ == '__main__':
    main()
