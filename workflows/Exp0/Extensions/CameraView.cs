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
                return new CameraView { Observations = input.Item1, Contours = input.Item2, Homography = homography, Centre = centre };
            });
        });
    }

    static IReadOnlyList<ValueTuple<double, double>> Pairs(Point2f[] points)
    {
        return points.Select(p => ValueTuple.Create((double)p.X, (double)p.Y)).ToList();
    }
}
