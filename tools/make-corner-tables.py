#!/usr/bin/env python3
"""Fits the Bezier handle lengths of superellipse corners and writes src/Egami.Drawing/Geometry/CornerTables.cs.

The unit curve is x^n + y^n = 1 with n = 2^K (CSS Borders 4, corner-shape). Each half, from the axis to the 45-degree point, is
one cubic (two above 250 units, split where the tangent is 10 degrees) with exact end tangents, so only the handle lengths are
free. They are chosen to make the largest distance between curve and cubic small, at the K values in NODES, and Egami
interpolates them linearly in K. Needs numpy and scipy. Run it from the repository root; --check only prints the largest error
of the interpolated table.
"""
import sys

import numpy as np
from scipy.optimize import minimize
from scipy.spatial import cKDTree

# Above the last node Egami draws a square (or notched) corner: it is then within 0.05% of the radius.
NODES = [0, 0.0625, 0.125, 0.25, 0.375, 0.5, 0.625, 0.75, 0.875, 1, 1.0625, 1.09375, 1.125, 1.125001, 1.140625, 1.15625, 1.1875, 1.25, 1.375, 1.5, 1.75, 2, 2.25, 2.5, 3, 3.5, 4, 4.5, 5, 5.5, 6, 7, 8, 9, 10, 11]
SPLIT = 10.0
KAPPA45 = 4 / 3 * np.tan(np.pi / 16)


def half_point(n):
    return 0.5 ** (1 / n)


def exact(n, count=100001):
    """The curve from the 45-degree point to (0, 1), by angle, safe for large n."""
    th = np.linspace(np.pi / 4, np.pi / 2, count)
    c, s = np.cos(th).clip(0), np.sin(th)
    mx = np.maximum(c, s)
    r = 1 / (mx * ((c / mx) ** n + (s / mx) ** n) ** (1 / n))
    return np.stack([r * c, r * s], 1)


def bez(p, count=1500):
    t = np.linspace(0, 1, count)[:, None]
    u = 1 - t
    return u ** 3 * p[0] + 3 * u * u * t * p[1] + 3 * u * t * t * p[2] + t ** 3 * p[3]


def distance(curve, tree, part):
    """The larger of cubic-to-curve and curve-to-cubic."""
    return max(tree.query(curve)[0].max(), cKDTree(curve).query(part)[0].max())


def half_controls(n, v):
    """The one-cubic half: (0,1), (p,1), (h-q,h+q), (h,h) with p = 1 - a(1-h) and q = b(1-h)."""
    h = half_point(n)
    p, q = 1 - v[0] * (1 - h), v[1] * (1 - h)
    return np.array([[0, 1], [p, 1], [h - q, h + q], [h, h]])


def fit_half(k, start, smooth):
    n = 2.0 ** k
    points = exact(n)
    tree, part = cKDTree(points), points[::50]
    low, high = np.array([0.5, 0.2]), np.array([4.5, 1.6])

    def error(v):
        return distance(bez(half_controls(n, v), 3000), tree, part)

    def objective(v):
        clipped = np.clip(v, low, high)
        return error(clipped) + smooth * np.sum((clipped - start) ** 2) + np.sum(np.abs(v - clipped))

    best = None
    for x0 in [start, start + [0.3, 0.1], start - [0.3, 0.1]]:
        x = np.clip(x0, low, high)
        result = minimize(objective, x, method="Nelder-Mead", options=dict(xatol=1e-6, fatol=1e-10, maxiter=300, initial_simplex=[x, x + [0.15, 0], x + [0, 0.1]]))
        if best is None or result.fun < best.fun:
            best = result
    return np.clip(best.x, low, high)


def fit_halves():
    circle = np.array([(1 - KAPPA45) / (1 - half_point(2)), KAPPA45 * half_point(2) / (1 - half_point(2))])
    table = {1: circle}
    for nodes in ([k for k in NODES if k > 1], [k for k in NODES if 0 < k < 1][::-1]):
        previous = circle
        for k in nodes:
            previous = table[k] = fit_half(k, previous, 1e-4)
    # At K = 0 the curve is the line x + y = 1: the handle from the axis has no length.
    table[0] = np.array([2.0, table[0.125][1]])
    return table


def tangent(degrees):
    return np.array([np.cos(np.radians(degrees)), -np.sin(np.radians(degrees))])


def split_point(n, degrees=SPLIT):
    """Where the tangent has turned by the given angle: (x/y)^(n-1) = tan(angle)."""
    ratio = np.tan(np.radians(degrees)) ** (1 / (n - 1))
    y = (1 + ratio ** n) ** (-1 / n)
    return np.array([ratio * y, y])


def quarter_controls(n, v):
    """The two-cubic half; v is the four handle lengths as fractions of their cubic's chord."""
    mid = split_point(n)
    ends = [(np.array([0.0, 1.0]), tangent(0), mid, tangent(SPLIT)), (mid, tangent(SPLIT), np.full(2, half_point(n)), tangent(45))]
    cubics = []
    for i, (p0, t0, p3, t1) in enumerate(ends):
        chord = np.linalg.norm(p3 - p0)
        cubics.append(np.array([p0, p0 + v[2 * i] * chord * t0, p3 - v[2 * i + 1] * chord * t1, p3]))
    return cubics


def fit_quarters():
    table = {}
    for k in [k for k in NODES if k >= 0.25]:
        n = 2.0 ** k
        points = exact(n, 200001)
        tree = cKDTree(points)
        mid = split_point(n)
        values = []
        for i in range(2):
            part = points[points[:, 1] >= mid[1]] if i == 0 else points[points[:, 1] <= mid[1]]

            def error(v):
                full = [0.3] * 4
                full[2 * i:2 * i + 2] = np.clip(v, 0, 1.5)
                return distance(bez(quarter_controls(n, full)[i], 2000), tree, part[::40]) + np.sum(np.abs(v - np.clip(v, 0, 1.5)))

            best = None
            for x0 in [np.array([0.3, 0.3]), np.array([0.8, 0.05]), np.array([0.1, 0.6])]:
                result = minimize(error, x0, method="Nelder-Mead", options=dict(xatol=1e-7, fatol=1e-9, maxiter=400, initial_simplex=[x0, x0 + [0.1, 0], x0 + [0, 0.1]]))
                if best is None or result.fun < best.fun:
                    best = result
            values.extend(np.clip(best.x, 0, 1.5))
        table[k] = np.array(values)
    return table


def interpolate(table, k):
    keys = sorted(table)
    return np.array([np.interp(k, keys, [table[key][i] for key in keys]) for i in range(len(table[keys[0]]))])


def check(halves, quarters):
    worst_half = worst_quarter = (0, 0)
    for k in np.concatenate([np.linspace(0.005, 1, 80), np.linspace(1, 11, 201)]):
        n = 2.0 ** k
        points = exact(n, 200001)
        tree = cKDTree(points)
        error = distance(bez(half_controls(n, interpolate(halves, k)), 3000), tree, points[::100])
        worst_half = max(worst_half, (error, k))
        if k >= 0.25:
            cubics = quarter_controls(n, interpolate(quarters, k))
            joined = np.concatenate([bez(c, 3000) for c in cubics])
            worst_quarter = max(worst_quarter, (distance(joined, tree, points[::100]), k))
    print(f"largest error, fraction of the radius: one cubic a half {worst_half[0]:.6f} at K={worst_half[1]:.3f}, "
          f"two cubics a half {worst_quarter[0]:.6f} at K={worst_quarter[1]:.3f}")


def rows(table, keys, width):
    return "\n".join("        " + " ".join(f"{v:.6f}f," for v in table[k][:width]) + f" // K = {k}" for k in keys)


def main():
    halves, quarters = fit_halves(), fit_quarters()
    check(halves, quarters)
    if "--check" in sys.argv:
        return
    text = f"""// Generated by tools/make-corner-tables.py. Do not edit.
namespace Egami.Drawing.Geometry;

/// <summary>Fitted handle lengths of superellipse corners, at the K values of <see cref="Nodes"/>.</summary>
internal static class CornerTables
{{
    /// <summary>The K values.</summary>
    internal static ReadOnlySpan<float> Nodes =>
    [
        {", ".join(f"{k}f" for k in NODES)},
    ];

    /// <summary>One cubic a half: a and b of p = 1 - a(1 - h) and q = b(1 - h).</summary>
    internal static ReadOnlySpan<float> Halves =>
    [
{rows(halves, NODES, 2)}
    ];

    /// <summary>The first K of <see cref="Quarters"/> in <see cref="Nodes"/>.</summary>
    internal const int FirstQuarterNode = {NODES.index(0.25)};

    /// <summary>Two cubics a half, split where the tangent has turned {SPLIT:g} degrees: the four handles over their chords.</summary>
    internal static ReadOnlySpan<float> Quarters =>
    [
{rows(quarters, [k for k in NODES if k >= 0.25], 4)}
    ];
}}
"""
    with open("src/Egami.Drawing/Geometry/CornerTables.cs", "w", encoding="utf-8", newline="\n") as f:
        f.write(text)


if __name__ == "__main__":
    main()
