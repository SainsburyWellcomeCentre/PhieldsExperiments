"""One line per camera that says whether it is aligned, sharp and trusted by the network as well as the others.

Usage:
    python camera_quality.py <dataset folder>
    python camera_quality.py <dataset folder> --recording <session folder> --chunk <chunk> --ffmpeg <ffmpeg.exe>

Nothing here runs the tracker. The numbers come from the blobs of each camera as the dataset stores them and,
with --recording, from the video of each camera.

  Apart       How far the camera places a mouse from where another camera places the same mouse, in mm:
              the median for each other camera, averaged over them. A badly registered camera stands out.
  After shift The same once the constant shift between each two cameras is taken out: what a shift cannot
              correct, which is scale, lens distortion and noise.
  Noise       How much the centre of a nearly still mouse moves from frame to frame, in mm.
  Rejected    The share of its blobs the network calls not an animal. Empty when the dataset was detected
              with the reject rule on, because those blobs are then already gone.
  Certainty   The network's mean score for the identity it prefers, for blobs of one mouse.
  Size        The length of a mouse in this camera against the median camera, in percent. A camera whose
              scale is off shows here.
  Blur        The mean width of the edges in its image, in pixels (ffmpeg's blurdetect). A camera out of
              focus has wider edges. Every camera of the recording is measured, also those with no blobs
              in the dataset.

Pairs of blobs are the same mouse when they are on the same frame within 70 mm of each other, with no other
blob of either camera within 150 mm.
"""
import argparse, collections, csv, json, math, os, subprocess, sys

REJECT_CLASS = 4
REJECT_SCORE = 0.5


def median(values):
    s = sorted(values)
    return s[len(s) // 2] if s else float('nan')


def load(folder, index):
    frames = collections.OrderedDict()
    path = os.path.join(folder, 'observations_cam%d.csv' % index)
    for r in csv.DictReader(open(path)):
        f = int(r['Frame'])
        blobs = frames.setdefault(f, [])
        if r['Index'] == '-1':
            continue
        scores = [float(v) for v in r['Scores'].split()] if r['Scores'] else []
        blobs.append((float(r['X']), float(r['Y']), float(r['Width']), float(r['Height']), float(r['Quality']), scores))
    return frames


def alone(blob, blobs):
    return sum(1 for b in blobs if math.hypot(b[0] - blob[0], b[1] - blob[1]) < 150) == 1


def pairs(a, b):
    out = []
    for f, blobs in a.items():
        others = b.get(f)
        if not others:
            continue
        for p in blobs:
            if p[4] < 1 or not alone(p, blobs):
                continue
            near = [q for q in others if math.hypot(p[0] - q[0], p[1] - q[1]) < 150]
            if len(near) == 1 and math.hypot(p[0] - near[0][0], p[1] - near[0][1]) < 70:
                out.append((near[0][0] - p[0], near[0][1] - p[1]))
    return out


def closure(cameras, shifts):
    """How far the shifts are from adding up around three cameras, in mm; zero when each camera is off by a constant."""
    worst = float('nan')
    for i, a in enumerate(cameras):
        for j, b in enumerate(cameras[i + 1:], i + 1):
            for c in cameras[j + 1:]:
                if (a, b) in shifts and (b, c) in shifts and (a, c) in shifts:
                    gap = math.hypot(shifts[(a, b)][0] + shifts[(b, c)][0] - shifts[(a, c)][0],
                                     shifts[(a, b)][1] + shifts[(b, c)][1] - shifts[(a, c)][1])
                    worst = gap if math.isnan(worst) else max(worst, gap)
    return worst


def noise(frames):
    """The spread per axis of the centre of a nearly still mouse, from its second difference over three frames."""
    values = []
    for f, blobs in frames.items():
        before, after = frames.get(f - 1), frames.get(f + 1)
        if not before or not after:
            continue
        for p in blobs:
            if p[4] < 1 or not alone(p, blobs):
                continue
            a = [q for q in before if math.hypot(p[0] - q[0], p[1] - q[1]) < 25]
            c = [q for q in after if math.hypot(p[0] - q[0], p[1] - q[1]) < 25]
            if len(a) != 1 or len(c) != 1:
                continue
            if math.hypot(c[0][0] - a[0][0], c[0][1] - a[0][1]) > 5:  # faster than 100 mm/s at 40 Hz
                continue
            values.append(math.hypot(c[0][0] - 2 * p[0] + a[0][0], c[0][1] - 2 * p[1] + a[0][1]))
    # The second difference of independent errors has six times their variance; the median of a length in
    # two dimensions is 1.1774 times the spread per axis.
    return median(values) / (1.1774 * math.sqrt(6)) if values else float('nan'), len(values)


def blur(ffmpeg, video, every):
    out = subprocess.run([ffmpeg, '-hide_banner', '-nostats', '-i', video, '-vf',
                          "select='not(mod(n\\,%d))',blurdetect,metadata=print:key=lavfi.blur:file=-" % every,
                          '-fps_mode', 'passthrough', '-f', 'null', '-'], capture_output=True, text=True).stdout
    values = [float(line.split('=')[1]) for line in out.splitlines() if line.startswith('lavfi.blur=')]
    return median(values), len(values)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('dataset')
    parser.add_argument('--recording', help='the folder of the recording session, with one folder per camera')
    parser.add_argument('--chunk', help='the part of the video names after the camera name')
    parser.add_argument('--ffmpeg', default='ffmpeg')
    parser.add_argument('--every', type=int, default=1000, help='measure the blur of one frame in this many')
    parser.add_argument('--output', help='the file to write; default <dataset folder>/camera_quality.csv')
    args = parser.parse_args()

    dataset = json.load(open(os.path.join(args.dataset, 'dataset.json')))
    names = collections.OrderedDict((c['index'], c['name']) for c in dataset['cameras']
                                    if os.path.exists(os.path.join(args.dataset, 'observations_cam%d.csv' % c['index'])))
    cams = {i: load(args.dataset, i) for i in names}
    rejected_known = str(dataset.get('source', {}).get('p:RejectClass', '')) == '-1' or dataset.get('kind') == 'synthetic'

    shifts, spread, apart = {}, collections.defaultdict(list), collections.defaultdict(list)
    order = list(names)
    for i, a in enumerate(order):
        for b in order[i + 1:]:
            p = pairs(cams[a], cams[b])
            if len(p) < 200:
                continue
            s = (median([q[0] for q in p]), median([q[1] for q in p]))
            shifts[(a, b)] = s
            rest = median([math.hypot(q[0] - s[0], q[1] - s[1]) for q in p])
            whole = median([math.hypot(q[0], q[1]) for q in p])
            for camera in (a, b):
                spread[camera].append(rest)
                apart[camera].append(whole)

    rows = []
    for i, name in names.items():
        frames = cams[i]
        blobs = [b for f in frames.values() for b in f]
        single = [b for f in frames.values() for b in f if b[4] >= 1 and alone(b, f)]
        sigma, count = noise(frames)
        scored = [b for b in blobs if len(b[5]) > REJECT_CLASS]
        row = collections.OrderedDict()
        row['Camera'] = name
        row['Blobs per frame'] = '%.2f' % (len(blobs) / max(len(frames), 1))
        row['Apart mm'] = '%.1f' % (sum(apart[i]) / len(apart[i])) if apart[i] else ''
        row['After shift mm'] = '%.1f' % (sum(spread[i]) / len(spread[i])) if spread[i] else ''
        row['Noise mm'] = '%.2f' % sigma
        row['Rejected %'] = '%.1f' % (100.0 * sum(1 for b in scored if b[5][REJECT_CLASS] >= REJECT_SCORE) / len(scored)) if scored and rejected_known else ''
        certain = [max(b[5][:REJECT_CLASS]) for b in single if len(b[5]) > REJECT_CLASS and b[5][REJECT_CLASS] < REJECT_SCORE]
        row['Certainty'] = '%.2f' % (sum(certain) / len(certain)) if certain else ''
        row['_length'] = median([max(b[2], b[3]) for b in single])
        rows.append(row)
    lengths = [r['_length'] for r in rows if not math.isnan(r['_length'])]
    middle = median(lengths)
    for r in rows:
        r['Size %'] = '%+.1f' % (100.0 * (r.pop('_length') / middle - 1)) if lengths else ''
        r['Blur px'] = ''

    if args.recording and args.chunk:
        seen = {r['Camera']: r for r in rows}
        for name in sorted(os.listdir(args.recording)):
            video = os.path.join(args.recording, name, '%s_%s.avi' % (name, args.chunk))
            if not os.path.exists(video):
                continue
            value, count = blur(args.ffmpeg, video, args.every)
            if not count:
                continue
            if name not in seen:
                seen[name] = collections.OrderedDict((k, '') for k in rows[0]) if rows else collections.OrderedDict()
                seen[name]['Camera'] = name
                rows.append(seen[name])
            seen[name]['Blur px'] = '%.2f' % value

    head = list(rows[0].keys())
    widths = [max(len(h), max(len(str(r.get(h, ''))) for r in rows)) for h in head]
    print('  '.join(h.ljust(w) for h, w in zip(head, widths)))
    for r in rows:
        print('  '.join(str(r.get(h, '')).ljust(w) for h, w in zip(head, widths)))
    for (a, b), s in shifts.items():
        print('shift %s to %s: (%.1f, %.1f) mm' % (names[a], names[b], s[0], s[1]))
    gap = closure(order, shifts)
    if not math.isnan(gap):
        print('the shifts fail to add up around the cameras by %.1f mm%s' % (
            gap, ': the disagreement changes over the floor, so no single shift per camera corrects it' if gap > 5 else ''))
    output = args.output or os.path.join(args.dataset, 'camera_quality.csv')
    with open(output, 'w', newline='') as f:
        writer = csv.DictWriter(f, fieldnames=head)
        writer.writeheader()
        writer.writerows(rows)
    print('wrote ' + output)


if __name__ == '__main__':
    sys.exit(main())
