"""How far apart two cameras place the same mouse, and how much a correction fitted from the blobs removes.

Usage: python camera_disagreement.py <dataset folder>
Pairs are blobs of two cameras on the same frame within 70 mm of each other, with no other blob of either
camera within 150 mm, both well inside their images. Corrections are fitted on every other pair and judged
on the rest.
"""
import csv, math, collections, sys


def load(folder, c):
    d = collections.defaultdict(list)
    for r in csv.DictReader(open('%s/observations_cam%d.csv' % (folder, c))):
        if r['Index'] == '-1':
            continue
        d[int(r['Frame'])].append((float(r['X']), float(r['Y']), float(r['Quality'])))
    return d


def pairs(cams, a, b):
    out = []
    for f in cams[a]:
        if f not in cams[b]:
            continue
        for (x, y, q) in cams[a][f]:
            if q < 1:
                continue
            near = [(math.hypot(x - x2, y - y2), x2, y2) for (x2, y2, q2) in cams[b][f] if math.hypot(x - x2, y - y2) < 150]
            if len(near) == 1 and near[0][0] < 70 and sum(1 for (x1, y1, _) in cams[a][f] if math.hypot(x - x1, y - y1) < 150) == 1:
                out.append((x, y, near[0][1], near[0][2]))
    return out


def solve(rows, targets):
    """Least squares by the normal equations."""
    n = len(rows[0])
    ata = [[0.0] * n for _ in range(n)]
    atb = [0.0] * n
    for r, t in zip(rows, targets):
        for i in range(n):
            atb[i] += r[i] * t
            for j in range(n):
                ata[i][j] += r[i] * r[j]
    for i in range(n):
        p = max(range(i, n), key=lambda k: abs(ata[k][i]))
        ata[i], ata[p] = ata[p], ata[i]
        atb[i], atb[p] = atb[p], atb[i]
        for k in range(i + 1, n):
            f = ata[k][i] / ata[i][i]
            for j in range(i, n):
                ata[k][j] -= f * ata[i][j]
            atb[k] -= f * atb[i]
    x = [0.0] * n
    for i in reversed(range(n)):
        x[i] = (atb[i] - sum(ata[i][j] * x[j] for j in range(i + 1, n))) / ata[i][i]
    return x


def spread(values):
    s = sorted(values)
    return s[len(s) // 2], s[int(0.9 * (len(s) - 1))]


def main(folder):
    cams = {c: load(folder, c) for c in (3, 4, 5)}
    for a, b in ((3, 5), (4, 5), (3, 4)):
        p = pairs(cams, a, b)
        if len(p) < 200:
            print('cameras %d and %d: %d pairs, too few' % (a, b, len(p)))
            continue
        fit, test = p[0::2], p[1::2]
        print('cameras %d and %d: %d pairs' % (a, b, len(p)))
        print('   as they are         median %.1f mm, 90%% under %.1f' % spread([math.hypot(q[2] - q[0], q[3] - q[1]) for q in test]))
        sx = sorted(q[2] - q[0] for q in fit)[len(fit) // 2]
        sy = sorted(q[3] - q[1] for q in fit)[len(fit) // 2]
        print('   one shift (%.1f, %.1f)   median %.1f mm, 90%% under %.1f' % ((sx, sy) + spread([math.hypot(q[2] - q[0] - sx, q[3] - q[1] - sy) for q in test])))
        for name, basis in (('affine', lambda x, y: [x, y, 1.0]),
                            ('quadratic', lambda x, y: [x, y, 1.0, x * x / 1e3, y * y / 1e3, x * y / 1e3])):
            rows = [basis(q[0], q[1]) for q in fit]
            mx = solve(rows, [q[2] for q in fit])
            my = solve(rows, [q[3] for q in fit])
            err = []
            for q in test:
                r = basis(q[0], q[1])
                err.append(math.hypot(sum(m * v for m, v in zip(mx, r)) - q[2], sum(m * v for m, v in zip(my, r)) - q[3]))
            print('   %-10s          median %.1f mm, 90%% under %.1f' % ((name,) + spread(err)), end='')
            if name == 'affine':
                print('   (scale x %.3f, y %.3f)' % (mx[0], my[1]))
            else:
                print()


if __name__ == '__main__':
    main(sys.argv[1])
