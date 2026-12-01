using System.Text.Json.Serialization;
using BubbyBeam.Core.Geometry;

namespace BubbyBeam.Core.Mapping;

[JsonConverter(typeof(JsonStringEnumConverter<SurfaceShape>))]
public enum SurfaceShape { Quad, Triangle, Circle, Freeform }

[JsonConverter(typeof(JsonStringEnumConverter<SourceKind>))]
public enum SourceKind
{
    /// <summary>Still picture.</summary>
    Image,
    TestPattern,
    /// <summary>Animated GIF (decoded frame by frame, not as a video).</summary>
    Gif,
    /// <summary>Video file played with Media Foundation (hardware decoding when available).</summary>
    Video,
    /// <summary>Live picture of another application's window (Windows.Graphics.Capture).</summary>
    Window,
    /// <summary>A live analogue wall clock (drawn by BubbyBeam, updates every second).</summary>
    Clock,
    /// <summary>A built-in generative effect drawn live on the GPU (see <see cref="Studio.EffectCatalog"/>).</summary>
    Effect,
    /// <summary>A 3D model (OBJ/STL/GLB) rendered with light, optionally turning slowly.</summary>
    Model,
}

/// <summary>How a 3D model is shown.</summary>
public sealed record ModelSpec
{
    /// <summary>Turning speed in degrees per second (0 = still).</summary>
    public double Spin { get; init; } = 20;
    /// <summary>Tilt towards the viewer in degrees.</summary>
    public double Tilt { get; init; } = 15;
    /// <summary>Optional colour "#RRGGBB" replacing the model's own colours; empty = keep.</summary>
    public string Tint { get; init; } = "";
    /// <summary>0 = matte, 1 = shiny.</summary>
    public double Shine { get; init; } = 0.4;

    public ModelSpec Sanitized() => this with
    {
        Spin = double.IsFinite(Spin) ? Math.Clamp(Spin, -180, 180) : 20,
        Tilt = double.IsFinite(Tilt) ? Math.Clamp(Tilt, -89, 89) : 15,
        Tint = Studio.WallSettings.TryParseColor(Tint, out _) ? Tint : "",
        Shine = double.IsFinite(Shine) ? Math.Clamp(Shine, 0, 1) : 0.4,
    };
}

/// <summary>How to find a captured application window again after it was closed and reopened.</summary>
public sealed record WindowMatch
{
    public string ProcessName { get; init; } = "";
    public string Title { get; init; } = "";
    public string ClassName { get; init; } = "";
}

[JsonConverter(typeof(JsonStringEnumConverter<TestPatternKind>))]
public enum TestPatternKind { Grid, Checker, ColorBars, Corners }

/// <summary>Something that can be shown on a surface. Replaceable without touching the surface.</summary>
public sealed record ContentSource
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "Content";
    public SourceKind Kind { get; init; }
    /// <summary>Copy of the file inside BubbyBeam's media folder (so moving the original doesn't break the setup).</summary>
    public string? FilePath { get; init; }
    public string? OriginalPath { get; init; }
    public int PixelWidth { get; init; }
    public int PixelHeight { get; init; }
    public TestPatternKind Pattern { get; init; } = TestPatternKind.Grid;

    // ---- animated media (GIF / video)
    public bool Loop { get; init; } = true;
    public bool AutoPlay { get; init; } = true;
    public double PlaybackRate { get; init; } = 1.0;
    public double Volume { get; init; } = 0.8;
    public bool Muted { get; init; }

    // ---- live window
    public WindowMatch? Window { get; init; }

    // ---- generative effect / 3D model
    public Studio.EffectSpec? Effect { get; init; }
    public ModelSpec? Model { get; init; }

    [JsonIgnore] public bool IsAnimated => Kind is SourceKind.Gif or SourceKind.Video or SourceKind.Window or SourceKind.Clock or SourceKind.Effect or SourceKind.Model;

    public const double MinRate = 0.25, MaxRate = 4;

    public ContentSource Sanitized() => this with
    {
        PlaybackRate = double.IsFinite(PlaybackRate) ? Math.Clamp(PlaybackRate, MinRate, MaxRate) : 1,
        Volume = double.IsFinite(Volume) ? Math.Clamp(Volume, 0, 1) : 0.8,
        Effect = Effect?.Sanitized(),
        Model = Model?.Sanitized(),
    };

    [JsonIgnore] public double Aspect => PixelHeight > 0 ? (double)PixelWidth / PixelHeight : 16.0 / 9.0;
}

/// <summary>Fractions trimmed from each side of the source (0 = none).</summary>
public readonly record struct Crop(double Left, double Top, double Right, double Bottom)
{
    public const double MaxTotal = 0.95;
    public static Crop None => default;

    public Crop Sanitized()
    {
        static double C(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, MaxTotal) : 0;
        double l = C(Left), t = C(Top), r = C(Right), b = C(Bottom);
        if (l + r > MaxTotal) r = MaxTotal - l;
        if (t + b > MaxTotal) b = MaxTotal - t;
        return new Crop(l, t, r, b);
    }

    /// <summary>Surface UV (0..1) → source texture UV after cropping.</summary>
    public Vec2 Apply(Vec2 uv) => new(Left + uv.X * (1 - Left - Right), Top + uv.Y * (1 - Top - Bottom));
}

/// <summary>
/// Grid of control points in output space (normalized display coordinates), row-major, (Cols+1)×(Rows+1) points.
/// Dragging points bends the content; between points the mapping is bilinear.
/// </summary>
public sealed record WarpMesh
{
    public int Cols { get; init; }
    public int Rows { get; init; }
    public IReadOnlyList<Vec2> Points { get; init; } = Array.Empty<Vec2>();

    public const int MaxDivisions = 16;

    public int Index(int col, int row) => row * (Cols + 1) + col;

    [JsonIgnore]
    public bool IsValid =>
        Cols >= 1 && Rows >= 1 && Cols <= MaxDivisions && Rows <= MaxDivisions &&
        Points.Count == (Cols + 1) * (Rows + 1) && Points.All(p => p.IsFinite);

    /// <summary>Mesh that reproduces a corner-pin exactly at its control points.</summary>
    public static WarpMesh FromHomography(Homography h, int cols, int rows)
    {
        cols = Math.Clamp(cols, 1, MaxDivisions);
        rows = Math.Clamp(rows, 1, MaxDivisions);
        var pts = new Vec2[(cols + 1) * (rows + 1)];
        for (int r = 0; r <= rows; r++)
            for (int c = 0; c <= cols; c++)
                pts[r * (cols + 1) + c] = h.Map(new Vec2((double)c / cols, (double)r / rows));
        return new WarpMesh { Cols = cols, Rows = rows, Points = pts };
    }

    public Vec2 Evaluate(Vec2 uv)
    {
        double u = Math.Clamp(uv.X, 0, 1) * Cols, v = Math.Clamp(uv.Y, 0, 1) * Rows;
        int c = Math.Min((int)u, Cols - 1), r = Math.Min((int)v, Rows - 1);
        double fu = u - c, fv = v - r;
        var p00 = Points[Index(c, r)]; var p10 = Points[Index(c + 1, r)];
        var p01 = Points[Index(c, r + 1)]; var p11 = Points[Index(c + 1, r + 1)];
        return Vec2.Lerp(Vec2.Lerp(p00, p10, fu), Vec2.Lerp(p01, p11, fu), fv);
    }

    public WarpMesh WithPoint(int index, Vec2 p)
    {
        var arr = Points.ToArray();
        arr[index] = p;
        return this with { Points = arr };
    }
}

/// <summary>
/// A projection surface: an area of the projector that shows a content source, warped by corner pin (default)
/// or by a mesh. The visible area is a shape (quad/triangle/circle/freeform) defined in the content's UV space,
/// so the shape bends together with the content.
/// </summary>
public sealed record Surface
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "Surface";
    public SurfaceShape Shape { get; init; } = SurfaceShape.Quad;
    public Guid? SourceId { get; init; }
    /// <summary>Output-space corners (normalized display coordinates): top-left, top-right, bottom-right, bottom-left.</summary>
    public IReadOnlyList<Vec2> Corners { get; init; } = Array.Empty<Vec2>();
    /// <summary>When set, the mesh defines the warp instead of the corners.</summary>
    public WarpMesh? Mesh { get; init; }
    /// <summary>Shape outline in UV space (Triangle/Freeform). Empty = shape default.</summary>
    public IReadOnlyList<Vec2> ShapePoints { get; init; } = Array.Empty<Vec2>();
    public Crop Crop { get; init; }
    public double Opacity { get; init; } = 1;
    public bool Visible { get; init; } = true;
    public bool Locked { get; init; }
    /// <summary>Wall Illusion Studio: a frame (or shelf) around this surface, with shadow and glass. Null = plain surface.</summary>
    public BubbyBeam.Core.Studio.FrameSpec? Frame { get; init; }
}
