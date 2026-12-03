using Bonsai;
using Bonsai.MultiAnimalTracking;
using Bonsai.Vision;
using OpenCV.Net;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reactive.Linq;

/// <summary>
/// The centre of projection of a camera: the floor point under it and its height, in the units of the
/// tracking frame.
/// </summary>
[TypeConverter(typeof(ExpandableObjectConverter))]
public class CameraCentre
{
    public double X { get; set; }

    public double Y { get; set; }

    public double Height { get; set; }

    /// <summary>
    /// Finds the centre of a pinhole camera from its homography from image pixels to the floor, with the
    /// principal point at the image centre and square pixels.
    /// </summary>
    /// <remarks>
    /// The inverse homography maps the floor into the image and is K [r1 r2 t] up to scale, so the focal
    /// length gives the rotation R and translation t, and the centre is -R^T t. The focal length has to be
    /// known: for a camera looking almost straight down, a camera twice as high with a lens twice as
    /// long gives the same homography.
    /// </remarks>
    /// <param name="homography">The 3x3 homography from image pixels to the floor, in row-major order.</param>
    /// <param name="focalLength">The focal length of the lens in pixels.</param>
    /// <param name="imageSize">The size of the camera image in pixels.</param>
    public static CameraCentre FromHomography(IReadOnlyList<double> homography, double focalLength, Size imageSize)
    {
        var h = homography;
        // The adjugate is the inverse up to scale, which the normalisation below removes.
        var a = new[]
        {
            h[4] * h[8] - h[5] * h[7], h[2] * h[7] - h[1] * h[8], h[1] * h[5] - h[2] * h[4],
            h[5] * h[6] - h[3] * h[8], h[0] * h[8] - h[2] * h[6], h[2] * h[3] - h[0] * h[5],
            h[3] * h[7] - h[4] * h[6], h[1] * h[6] - h[0] * h[7], h[0] * h[4] - h[1] * h[3]
        };

        // M = K^-1 H^-1, with K the camera matrix.
        double cx = imageSize.Width / 2.0, cy = imageSize.Height / 2.0, f = focalLength;
        var m = new[]
        {
            (a[0] - cx * a[6]) / f, (a[1] - cx * a[7]) / f, (a[2] - cx * a[8]) / f,
            (a[3] - cy * a[6]) / f, (a[4] - cy * a[7]) / f, (a[5] - cy * a[8]) / f,
            a[6], a[7], a[8]
        };

        // The first two columns are unit vectors of the rotation; the camera is in front of the floor.
        var scale = 2.0 / (Norm(m[0], m[3], m[6]) + Norm(m[1], m[4], m[7]));
        if (m[8] * scale < 0) scale = -scale;
        double r1x = m[0] * scale, r1y = m[3] * scale, r1z = m[6] * scale;
        double r2x = m[1] * scale, r2y = m[4] * scale, r2z = m[7] * scale;
        double tx = m[2] * scale, ty = m[5] * scale, tz = m[8] * scale;
        double r3x = r1y * r2z - r1z * r2y, r3y = r1z * r2x - r1x * r2z, r3z = r1x * r2y - r1y * r2x;
        return new CameraCentre
        {
            X = -(r1x * tx + r1y * ty + r1z * tz),
            Y = -(r2x * tx + r2y * ty + r2z * tz),
            Height = Math.Abs(r3x * tx + r3y * ty + r3z * tz)
        };
    }

    static double Norm(double x, double y, double z)
    {
        return Math.Sqrt(x * x + y * y + z * z);
    }

    public override string ToString()
    {
        return string.Format(CultureInfo.InvariantCulture, "({0:F0}, {1:F0}) at {2:F0}", X, Y, Height);
    }
}

/// <summary>
/// One camera's view of a frame: its observations on the floor, its contours on the floor, and the
/// geometry of the camera that saw them.
/// </summary>
public class CameraView
{
    /// <summary>Gets the number of the camera, as set on its ProjectDetections.</summary>
    public int Camera
    {
        get { return Observations != null ? Observations.Camera : -1; }
    }

    /// <summary>Gets or sets the camera's observations, projected onto the floor.</summary>
    public ViewObservationCollection Observations { get; set; }

    /// <summary>Gets or sets the camera's contours, projected onto the floor.</summary>
    public Contours Contours { get; set; }

    /// <summary>Gets or sets the homography from the camera's image pixels to the floor.</summary>
    public Homography Homography { get; set; }

    /// <summary>Gets or sets the camera's centre of projection.</summary>
    public CameraCentre Centre { get; set; }

    public override string ToString()
    {
        return string.Format(CultureInfo.InvariantCulture, "camera {0}: {1} observations, centre {2}",
            Camera, Observations != null ? Observations.Count : 0, Centre);
    }
}

/// <summary>
/// The two ends of each contour along its major axis, given to the observation of the same blob, so that the
/// tracker's filter can hold the body axis and length of each animal.
/// </summary>
static class ContourEnds
{
    // How far the centroid of a contour may lie from the centre of the observation of the same blob.
    const double MatchDistance = 30.0;

    /// <summary>
    /// Returns the observations with the ends of the contour nearest each, or the observations themselves
    /// when there is nothing to add. The ends are where the contour reaches furthest along its major axis,
    /// taken on the axis itself, as TrackHeadTail takes them.
    /// </summary>
    public static ViewObservationCollection Attach(ViewObservationCollection observations, Contours contours)
    {
        if (observations == null || contours == null || observations.Count == 0) return observations;
        var centres = new List<Point2d>();
        var ends = new List<BodyEnds>();
        for (var contour = contours.FirstContour; contour != null; contour = contour.HNext)
        {
            var points = contour.ToArray<Point>();
            if (points.Length < 3) continue;
            var component = ConnectedComponent.FromContour(contour);
            if (!(component.Area > 0) || float.IsNaN(component.Centroid.X)) continue;
            double cx = component.Centroid.X, cy = component.Centroid.Y;
            double ux = Math.Cos(component.Orientation), uy = Math.Sin(component.Orientation);
            double min = double.MaxValue, max = double.MinValue;
            foreach (var p in points)
            {
                var s = (p.X - cx) * ux + (p.Y - cy) * uy;
                min = Math.Min(min, s);
                max = Math.Max(max, s);
            }
            var elongation = component.MinorAxisLength > 0 ? component.MajorAxisLength / component.MinorAxisLength : 0.0;
            centres.Add(new Point2d(cx, cy));
            ends.Add(new BodyEnds(cx + max * ux, cy + max * uy, cx + min * ux, cy + min * uy, elongation));
        }
        if (centres.Count == 0) return observations;

        var result = new ViewObservationCollection(observations.Camera);
        result.FrameId = observations.FrameId;
        result.Timestamp = observations.Timestamp;
        result.Viewpoint = observations.Viewpoint;
        var used = new bool[centres.Count];
        foreach (var observation in observations)
        {
            var box = observation.Box;
            var nearest = -1;
            var best = MatchDistance;
            for (int i = 0; i < centres.Count; i++)
            {
                if (used[i]) continue;
                var dx = centres[i].X - PackageFields.X(box);
                var dy = centres[i].Y - PackageFields.Y(box);
                var distance = Math.Sqrt(dx * dx + dy * dy);
                if (distance < best)
                {
                    best = distance;
                    nearest = i;
                }
            }
            if (nearest < 0) result.Add(observation);
            else
            {
                used[nearest] = true;
                // The ends are kept as offsets from the contour's centroid, moved onto the centre of the box.
                var e = ends[nearest];
                var sx = PackageFields.X(box) - centres[nearest].X;
                var sy = PackageFields.Y(box) - centres[nearest].Y;
                result.Add(observation.WithEnds(new BodyEnds(e.X1 + sx, e.Y1 + sy, e.X2 + sx, e.Y2 + sy, e.Elongation)));
            }
        }
        return result;
    }
}

/// <summary>
/// Represents an operator that joins a camera's observations and contours on the floor with the camera's
/// geometry, from the same reference points that project them.
/// </summary>
[Combinator]
[Description("Joins a camera's observations and contours on the floor with its homography and centre of projection, from the reference points that project them.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class CreateCameraView
{
    public CreateCameraView()
    {
        FocalLength = 1159.4;
        ImageSize = new Size(2448, 2048);
    }

    [Category("Geometry")]
    [Description("The reference points in the camera image, as given to ProjectDetections.")]
    public Point2f[] Source { get; set; }

    [Category("Geometry")]
    [Description("The same points on the floor, as given to ProjectDetections.")]
    public Point2f[] Destination { get; set; }

    [Category("Geometry")]
    [Description("The focal length of the lens in pixels: its focal length over the pixel size, as 4 mm / 3.45 um = 1159.4.")]
    public double FocalLength { get; set; }

    [Category("Geometry")]
    [Description("The size of the camera image in pixels; the principal point is taken at its centre.")]
    public Size ImageSize { get; set; }

    public IObservable<CameraView> Process(IObservable<Tuple<ViewObservationCollection, Contours>> source)
    {
        return Observable.Defer(() =>
        {
            Point2f[] currentSource = null;
            Point2f[] currentDestination = null;
            var currentFocalLength = double.NaN;
            var currentImageSize = new Size();
            Homography homography = null;
            CameraCentre centre = null;
            return source.Select(input =>
            {
                var points = Source;
                var destination = Destination;
                if (homography == null || points != currentSource || destination != currentDestination ||
                    FocalLength != currentFocalLength || ImageSize != currentImageSize)
                {
                    if (points == null || destination == null || points.Length < 4 || points.Length != destination.Length)
                    {
                        throw new InvalidOperationException("The camera needs at least four reference points, the same number in the image and on the floor.");
                    }
                    homography = Homography.FromCorrespondences(Pairs(points), Pairs(destination));
                    centre = CameraCentre.FromHomography(homography.Matrix, FocalLength, ImageSize);
                    currentSource = points;
                    currentDestination = destination;
                    currentFocalLength = FocalLength;
                    currentImageSize = ImageSize;
                }
                return new CameraView { Observations = ContourEnds.Attach(input.Item1, input.Item2), Contours = input.Item2, Homography = homography, Centre = centre };
            });
        });
    }

    static IReadOnlyList<ValueTuple<double, double>> Pairs(Point2f[] points)
    {
        return points.Select(p => ValueTuple.Create((double)p.X, (double)p.Y)).ToList();
    }
}
