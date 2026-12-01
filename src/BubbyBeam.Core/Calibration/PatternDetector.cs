using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;

namespace BubbyBeam.Core.Calibration;

/// <summary>Where the projected picture is in the camera image. Corners are camera pixels, in projector order
/// top-left, top-right, bottom-right, bottom-left (whichever way the phone was held).</summary>
public sealed record QuadDetection(bool Success, string Message, IReadOnlyList<Vec2> Corners, double CoverageFraction, double Contrast)
{
    public static QuadDetection Fail(string message, double coverage = 0, double contrast = 0) => new(false, message, Array.Empty<Vec2>(), coverage, contrast);
}

/// <summary>Something in front of (or very different from) the flat wall. Polygon in projector-normalized coordinates.</summary>
public sealed record Obstacle(IReadOnlyList<Vec2> Polygon, double AreaFraction, double MeanScore);

public sealed record ObstacleDetection(IReadOnlyList<Obstacle> Obstacles, int GridCols, int GridRows, bool[] Flags, double FlatFraction, bool Reliable);

/// <summary>
/// Pure image analysis for calibration (no camera, no UI). Steps:
/// 1) |pattern − inverse| lights up exactly the projected area → threshold (Otsu) → clean up → biggest blob.
/// 2) Four corners from the blob's extreme points, refined by fitting straight lines to its sides.
/// 3) Which corner is which: try the four rotations, keep the one where the checker colours match.
/// 4) Obstacles: map projector cells into the camera image and check the pattern there has the expected sign and
///    strength. Things in front of the wall shift the pattern (parallax) or swallow it (dark/glossy objects).
/// </summary>
public static class PatternDetector
{
    /// <summary>Below this brightness difference (0–255) the camera cannot see the pattern reliably.</summary>
    public const double MinContrast = 10;

    public static QuadDetection DetectQuad(GrayImage pattern, GrayImage inverse, CheckerPattern? p = null)
    {
        p ??= CheckerPattern.Primary;
        if (pattern.Width != inverse.Width || pattern.Height != inverse.Height) return QuadDetection.Fail("The camera pictures have different sizes (the phone may have rotated).");
        int w = pattern.Width, h = pattern.Height;
        var diff = new byte[w * h];
        for (int i = 0; i < diff.Length; i++) diff[i] = (byte)Math.Abs(pattern.Pixels[i] - inverse.Pixels[i]);
        var blurred = BoxBlur3(diff, w, h);
        int t = Otsu(blurred);
        double hi = 0, lo = 0; int nHi = 0, nLo = 0;
        foreach (var v in blurred) { if (v > t) { hi += v; nHi++; } else { lo += v; nLo++; } }
        double contrast = (nHi == 0 ? 0 : hi / nHi) - (nLo == 0 ? 0 : lo / nLo);
        if (nHi == 0 || contrast < MinContrast)
            return QuadDetection.Fail("The camera cannot see the test pattern. Point the phone at the projected picture, make the room darker, or raise the projector brightness.", 0, contrast);

        var bin = new bool[w * h];
        for (int i = 0; i < bin.Length; i++) bin[i] = blurred[i] > t;
        int r = Math.Max(2, Math.Max(w, h) / 160);
        bin = Morph(Morph(bin, w, h, r, dilate: true), w, h, r, dilate: false);
        var (blob, area) = LargestComponent(bin, w, h, eightConnected: false);
        double coverage = area / (double)(w * h);
        if (coverage < 0.03)
            return QuadDetection.Fail("The projected picture is too small in the camera view. Move closer or zoom so it fills most of the screen.", coverage, contrast);

        // Extreme points: top-left = min(x+y), top-right = max(x−y), bottom-right = max(x+y), bottom-left = min(x−y). Clockwise on screen.
        var boundary = new List<Vec2>();
        double minS = double.MaxValue, maxS = double.MinValue, minD = double.MaxValue, maxD = double.MinValue;
        Vec2 tl = default, tr = default, br = default, bl = default;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (!blob[i]) continue;
                double s = x + y, d = x - y;
                if (s < minS) { minS = s; tl = new Vec2(x, y); }
                if (s > maxS) { maxS = s; br = new Vec2(x, y); }
                if (d > maxD) { maxD = d; tr = new Vec2(x, y); }
                if (d < minD) { minD = d; bl = new Vec2(x, y); }
                if (x == 0 || y == 0 || x == w - 1 || y == h - 1 || !blob[i - 1] || !blob[i + 1] || !blob[i - w] || !blob[i + w])
                    boundary.Add(new Vec2(x, y));
            }
        var corners = Refine([tl, tr, br, bl], boundary);

        double margin = 0.01 * Math.Max(w, h);
        if (corners.Any(c => c.X < margin || c.Y < margin || c.X > w - 1 - margin || c.Y > h - 1 - margin))
            return QuadDetection.Fail("Part of the projected picture is outside the camera view. Hold the phone sideways (landscape), step back, or tap \"Wider view (0.5×)\" on the phone, until the whole picture and a little wall around it are visible.", coverage, contrast);
        if (!Homography.IsValidQuad(corners))
            return QuadDetection.Fail("The outline of the projected picture is not a clean four-sided shape. Make sure nothing large blocks the view.", coverage, contrast);

        // Which way up: the checker colours only match for the right rotation (180° flips every colour).
        double best = double.MinValue; int bestK = 0; double bestContrast = 0;
        for (int k = 0; k < 4; k++)
        {
            var rot = new[] { corners[k], corners[(k + 1) % 4], corners[(k + 2) % 4], corners[(k + 3) % 4] };
            double score = OrientationScore(rot, pattern, inverse, p, out double med);
            if (score > best) { best = score; bestK = k; bestContrast = med; }
        }
        if (best <= 0 || bestContrast < MinContrast / 2)
            return QuadDetection.Fail("Found a bright area but not the BubbyBeam test pattern. Close other lights or screens in view and try again.", coverage, contrast);
        var final = new[] { corners[bestK], corners[(bestK + 1) % 4], corners[(bestK + 2) % 4], corners[(bestK + 3) % 4] };
        return new QuadDetection(true, "Projected picture found.", final, coverage, bestContrast);
    }

    /// <summary>Sum over the pattern squares of (expected sign × measured difference). Also returns the median strength.</summary>
    private static double OrientationScore(IReadOnlyList<Vec2> corners, GrayImage a, GrayImage b, CheckerPattern p, out double median)
    {
        var H = Homography.SquareToQuad(corners);
        double sum = 0;
        var mags = new List<double>(p.Cols * p.Rows);
        for (int j = 0; j < p.Rows; j++)
            for (int i = 0; i < p.Cols; i++)
            {
                double u = (i + 0.5 - p.OffsetX) / p.Cols, v = (j + 0.5 - p.OffsetY) / p.Rows;
                if (u < 0 || v < 0 || u > 1 || v > 1) continue;
                var q = H.Map(new Vec2(u, v));
                if (!a.Contains(q.X, q.Y)) continue;
                double d = a.MeanAround(q.X, q.Y, 1) - b.MeanAround(q.X, q.Y, 1);
                double s = p.IsWhite(u, v) ? 1 : -1;
                sum += s * d;
                mags.Add(s * d);
            }
        median = Median(mags);
        return sum;
    }

    /// <summary>
    /// Finds parts of the projected area where the wall is not flat or not lit like the rest (furniture, a TV, a door
    /// frame). Pairs are (pattern, inverse, which pattern). Corners from <see cref="DetectQuad"/>.
    /// </summary>
    public static ObstacleDetection FindObstacles(IReadOnlyList<(GrayImage A, GrayImage B, CheckerPattern P)> pairs, IReadOnlyList<Vec2> corners,
        int cols = 96, int rows = 54, double threshold = 0.45, int minCells = 4)
    {
        if (pairs.Count == 0 || corners.Count != 4) throw new ArgumentException("Need captures and four corners.");
        var H = Homography.SquareToQuad(corners);
        int n = cols * rows;
        var score = new double[n];
        var known = new bool[n];
        for (int j = 0; j < rows; j++)
            for (int i = 0; i < cols; i++)
            {
                double sum = 0; int cnt = 0;
                for (int sy = 0; sy < 3; sy++)
                    for (int sx = 0; sx < 3; sx++)
                    {
                        double u = (i + (sx + 0.5) / 3) / cols, v = (j + (sy + 0.5) / 3) / rows;
                        int bestPair = -1; double bestEdge = 0.18;
                        for (int k = 0; k < pairs.Count; k++)
                        {
                            double e = pairs[k].P.EdgeDistance(u, v);
                            if (e > bestEdge) { bestEdge = e; bestPair = k; }
                        }
                        if (bestPair < 0) continue;
                        var (A, B, P) = pairs[bestPair];
                        var q = H.Map(new Vec2(u, v));
                        if (!A.Contains(q.X, q.Y)) continue;
                        double d = A.Sample(q.X, q.Y) - B.Sample(q.X, q.Y);
                        sum += (P.IsWhite(u, v) ? 1 : -1) * d;
                        cnt++;
                    }
                if (cnt > 0) { score[j * cols + i] = sum / cnt; known[j * cols + i] = true; }
            }

        var wall = new List<double>();
        for (int i = 0; i < n; i++) if (known[i] && score[i] > 0) wall.Add(score[i]);
        double reference = Median(wall);
        var flags = new bool[n];
        if (reference < MinContrast / 2) return new ObstacleDetection(Array.Empty<Obstacle>(), cols, rows, flags, 0, false);

        for (int j = 1; j < rows - 1; j++)        // outer ring skipped: small corner errors show up there first
            for (int i = 1; i < cols - 1; i++)
            {
                int k = j * cols + i;
                flags[k] = known[k] && score[k] / reference < threshold;
            }
        // Drop lone cells (noise), then close small gaps.
        var cleaned = new bool[n];
        for (int j = 1; j < rows - 1; j++)
            for (int i = 1; i < cols - 1; i++)
            {
                int k = j * cols + i;
                if (!flags[k]) continue;
                int nb = 0;
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) if ((dx | dy) != 0 && flags[k + dy * cols + dx]) nb++;
                cleaned[k] = nb >= 2;
            }
        cleaned = Morph(Morph(cleaned, cols, rows, 1, dilate: true), cols, rows, 1, dilate: false);

        var labels = new int[n];
        var obstacles = new List<Obstacle>();
        int flagged = cleaned.Count(f => f);
        int next = 0;
        for (int start = 0; start < n; start++)
        {
            if (!cleaned[start] || labels[start] != 0) continue;
            var cells = Flood(cleaned, labels, ++next, start, cols, rows, eightConnected: true);
            if (cells.Count < minCells || cells.Count > 0.6 * n) continue;
            var pts = new List<Vec2>(cells.Count * 4);
            double ms = 0;
            foreach (int c in cells)
            {
                int ci = c % cols, cj = c / cols;
                pts.Add(new Vec2((double)ci / cols, (double)cj / rows));
                pts.Add(new Vec2((double)(ci + 1) / cols, (double)cj / rows));
                pts.Add(new Vec2((double)(ci + 1) / cols, (double)(cj + 1) / rows));
                pts.Add(new Vec2((double)ci / cols, (double)(cj + 1) / rows));
                ms += score[c] / reference;
            }
            obstacles.Add(new Obstacle(ConvexHull(pts), (double)cells.Count / n, ms / cells.Count));
        }
        obstacles.Sort((x, y) => y.AreaFraction.CompareTo(x.AreaFraction));
        return new ObstacleDetection(obstacles, cols, rows, cleaned, 1 - (double)flagged / n, true);
    }

    /// <summary>How much two captures of the same pattern differ inside the projection, relative to the pattern contrast.
    /// A large value means the phone moved (or the room light changed) during calibration.</summary>
    public static double ChangeBetween(GrayImage first, GrayImage again, IReadOnlyList<Vec2> corners, double contrast)
    {
        if (first.Width != again.Width || first.Height != again.Height) return double.PositiveInfinity;
        var H = Homography.SquareToQuad(corners);
        var d = new List<double>();
        for (int j = 0; j < 18; j++)
            for (int i = 0; i < 32; i++)
            {
                var q = H.Map(new Vec2((i + 0.5) / 32, (j + 0.5) / 18));
                if (first.Contains(q.X, q.Y)) d.Add(Math.Abs(first.MeanAround(q.X, q.Y, 1) - again.MeanAround(q.X, q.Y, 1)));
            }
        return contrast <= 0 ? double.PositiveInfinity : Median(d) / contrast;
    }

    // ------------------------------------------------------------------ helpers

    private static Vec2[] Refine(Vec2[] c, List<Vec2> boundary)
    {
        var lines = new (Vec2 P, Vec2 D)[4];
        for (int s = 0; s < 4; s++)
        {
            Vec2 p0 = c[s], p1 = c[(s + 1) % 4], d = p1 - p0;
            double len = d.Length;
            if (len < 10) return c;
            var dir = d / len;
            double tol = Math.Max(3, 0.03 * len);
            double mx = 0, my = 0; int cnt = 0;
            var pts = new List<Vec2>();
            foreach (var q in boundary)
            {
                var rel = q - p0;
                double t = Vec2.Dot(rel, dir) / len;
                if (t < 0.12 || t > 0.88 || Math.Abs(Vec2.Cross(dir, rel)) > tol) continue;
                pts.Add(q); mx += q.X; my += q.Y; cnt++;
            }
            if (cnt < 8) return c;
            mx /= cnt; my /= cnt;
            double sxx = 0, sxy = 0, syy = 0;
            foreach (var q in pts) { double dx = q.X - mx, dy = q.Y - my; sxx += dx * dx; sxy += dx * dy; syy += dy * dy; }
            double ang = 0.5 * Math.Atan2(2 * sxy, sxx - syy);
            lines[s] = (new Vec2(mx, my), new Vec2(Math.Cos(ang), Math.Sin(ang)));
        }
        double diag = Math.Max(Vec2.Distance(c[0], c[2]), Vec2.Distance(c[1], c[3]));
        var outp = new Vec2[4];
        for (int i = 0; i < 4; i++)
        {
            var a = lines[(i + 3) % 4];
            var b = lines[i];
            double den = Vec2.Cross(a.D, b.D);
            if (Math.Abs(den) < 1e-6) { outp[i] = c[i]; continue; }
            double t = Vec2.Cross(b.P - a.P, b.D) / den;
            var x = a.P + a.D * t;
            outp[i] = x.IsFinite && Vec2.Distance(x, c[i]) < 0.04 * diag ? x : c[i];
        }
        return outp;
    }

    private static byte[] BoxBlur3(byte[] src, int w, int h)
    {
        var dst = new byte[src.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int sum = 0, n = 0;
                for (int yy = Math.Max(0, y - 1); yy <= Math.Min(h - 1, y + 1); yy++)
                    for (int xx = Math.Max(0, x - 1); xx <= Math.Min(w - 1, x + 1); xx++) { sum += src[yy * w + xx]; n++; }
                dst[y * w + x] = (byte)(sum / n);
            }
        return dst;
    }

    internal static int Otsu(byte[] px)
    {
        var hist = new long[256];
        foreach (var v in px) hist[v]++;
        long total = px.Length;
        double sumAll = 0;
        for (int i = 0; i < 256; i++) sumAll += i * (double)hist[i];
        double sumB = 0, bestVar = -1; long wB = 0; int best = 0;
        for (int t = 0; t < 256; t++)
        {
            wB += hist[t];
            if (wB == 0) continue;
            long wF = total - wB;
            if (wF == 0) break;
            sumB += t * (double)hist[t];
            double mB = sumB / wB, mF = (sumAll - sumB) / wF;
            double between = (double)wB * wF * (mB - mF) * (mB - mF);
            if (between > bestVar) { bestVar = between; best = t; }
        }
        return best;
    }

    /// <summary>Square-window dilation/erosion (separable, window clipped at the borders).</summary>
    internal static bool[] Morph(bool[] src, int w, int h, int r, bool dilate)
    {
        var tmp = new bool[src.Length];
        var dst = new bool[src.Length];
        var prefix = new int[Math.Max(w, h) + 1];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++) prefix[x + 1] = prefix[x] + (src[y * w + x] ? 1 : 0);
            for (int x = 0; x < w; x++)
            {
                int a = Math.Max(0, x - r), b = Math.Min(w - 1, x + r);
                int c = prefix[b + 1] - prefix[a];
                tmp[y * w + x] = dilate ? c > 0 : c == b - a + 1;
            }
        }
        for (int x = 0; x < w; x++)
        {
            for (int y = 0; y < h; y++) prefix[y + 1] = prefix[y] + (tmp[y * w + x] ? 1 : 0);
            for (int y = 0; y < h; y++)
            {
                int a = Math.Max(0, y - r), b = Math.Min(h - 1, y + r);
                int c = prefix[b + 1] - prefix[a];
                dst[y * w + x] = dilate ? c > 0 : c == b - a + 1;
            }
        }
        return dst;
    }

    private static (bool[] Blob, int Area) LargestComponent(bool[] bin, int w, int h, bool eightConnected)
    {
        var labels = new int[bin.Length];
        int bestLabel = 0, bestSize = 0, next = 0;
        for (int i = 0; i < bin.Length; i++)
        {
            if (!bin[i] || labels[i] != 0) continue;
            var cells = Flood(bin, labels, ++next, i, w, h, eightConnected);
            if (cells.Count > bestSize) { bestSize = cells.Count; bestLabel = next; }
        }
        var blob = new bool[bin.Length];
        for (int i = 0; i < bin.Length; i++) blob[i] = labels[i] == bestLabel && bestLabel != 0;
        return (blob, bestSize);
    }

    private static List<int> Flood(bool[] bin, int[] labels, int label, int start, int w, int h, bool eightConnected)
    {
        var cells = new List<int>();
        var stack = new Stack<int>();
        stack.Push(start);
        labels[start] = label;
        while (stack.Count > 0)
        {
            int c = stack.Pop();
            cells.Add(c);
            int x = c % w, y = c / w;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if ((dx | dy) == 0 || (!eightConnected && dx != 0 && dy != 0)) continue;
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    int k = ny * w + nx;
                    if (!bin[k] || labels[k] != 0) continue;
                    labels[k] = label;
                    stack.Push(k);
                }
        }
        return cells;
    }

    /// <summary>Andrew's monotone chain (consistent winding, no repeated end point).</summary>
    public static IReadOnlyList<Vec2> ConvexHull(IEnumerable<Vec2> points)
    {
        var p = points.Distinct().OrderBy(q => q.X).ThenBy(q => q.Y).ToList();
        if (p.Count < 3) return p;
        var hull = new Vec2[2 * p.Count];
        int k = 0;
        for (int i = 0; i < p.Count; i++)
        {
            while (k >= 2 && Vec2.Cross(hull[k - 1] - hull[k - 2], p[i] - hull[k - 2]) <= 0) k--;
            hull[k++] = p[i];
        }
        for (int i = p.Count - 2, t = k + 1; i >= 0; i--)
        {
            while (k >= t && Vec2.Cross(hull[k - 1] - hull[k - 2], p[i] - hull[k - 2]) <= 0) k--;
            hull[k++] = p[i];
        }
        return hull.Take(k - 1).ToArray();
    }

    private static double Median(List<double> v)
    {
        if (v.Count == 0) return 0;
        v.Sort();
        return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }
}
