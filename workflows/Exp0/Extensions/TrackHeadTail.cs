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
/// Represents an operator that estimates the head, tail and height of each tracked animal with an extended
/// Kalman filter over the blobs every camera sees, and adds them to the identity tracks.
/// </summary>
/// <remarks>
/// Each track has its own filter, whose state is the centroid on the floor and its velocity, the body axis
/// from tail to head and its turn rate, half the body length, how far the two ends lie ahead of the centroid,
/// and the height of the centroid. Every camera that sees the animal on its own measures the centroid of its
/// blob and the two ends of the blob along its major axis, as projected onto the plane of the contours through
/// the camera's centre, which comes with each camera's view, so the cameras disagree by the parallax of the
/// body and their disagreement gives the height. The two ends come unordered and take the order nearest the predicted head and tail; the axis turns
/// round when the animal moves backwards over FlipDistance, and is pulled towards the direction of motion
/// above HeadingSpeed. Filters follow track numbers, so a pose stays with its animal when an identity moves to
/// another track. The tracks' positions and velocities become those of the filter. This is an interim layer
/// over the multi-view tracker until its own filter holds the pose.
/// </remarks>
[Combinator]
[Description("Adds the head, tail, heading, body length and height of each tracked animal, from a Kalman filter over the blobs of every camera.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class TrackHeadTail
{
    public TrackHeadTail()
    {
        InitialHeight = 20.0;
        MaximumHeight = 80.0;
        AccelerationNoise = 2000.0;
        AngularAccelerationNoise = 40.0;
        LengthNoise = 10.0;
        AsymmetryNoise = 5.0;
        HeightNoise = 5.0;
        CentroidNoise = 8.0;
        EndNoise = 15.0;
        AnchorNoise = 30.0;
        AssociationDistance = 80.0;
        MinimumElongation = 1.5;
        ResetDistance = 150.0;
        HeadingSpeed = 60.0;
        HeadingNoise = 0.35;
        FlipDistance = 40.0;
        FrameRate = 20.0;
    }

    [Category("Geometry")]
    [Description("The height of the plane the contours were projected onto, in the units of the tracking frame; zero for the floor.")]
    public double ProjectionHeight { get; set; }

    [Category("Geometry")]
    [Description("The height of the centroid a new track starts from.")]
    public double InitialHeight { get; set; }

    [Category("Geometry")]
    [Description("The largest height of the centroid.")]
    public double MaximumHeight { get; set; }

    [Category("Motion")]
    [Description("The standard deviation of the acceleration of the centroid, in units per second squared.")]
    public double AccelerationNoise { get; set; }

    [Category("Motion")]
    [Description("The standard deviation of the angular acceleration of the body axis, in radians per second squared.")]
    public double AngularAccelerationNoise { get; set; }

    [Category("Motion")]
    [Description("How fast half the body length may drift, in units per square root of a second.")]
    public double LengthNoise { get; set; }

    [Category("Motion")]
    [Description("How fast the offset of the two ends ahead of the centroid may drift, in units per square root of a second.")]
    public double AsymmetryNoise { get; set; }

    [Category("Motion")]
    [Description("How fast the height of the centroid may drift, in units per square root of a second.")]
    public double HeightNoise { get; set; }

    [Category("Measurement")]
    [Description("The standard deviation of a blob centroid on the plane of the contours.")]
    public double CentroidNoise { get; set; }

    [Category("Measurement")]
    [Description("The standard deviation of an end of a blob along its major axis.")]
    public double EndNoise { get; set; }

    [Category("Measurement")]
    [Description("The standard deviation added to the tracker's position, used when no camera sees the animal on its own.")]
    public double AnchorNoise { get; set; }

    [Category("Measurement")]
    [Description("The distance within which a blob may be taken as the predicted centroid of a track.")]
    public double AssociationDistance { get; set; }

    [Category("Measurement")]
    [Description("The ratio of major to minor axis a blob needs for its ends to count; rounder blobs give only their centroid.")]
    public double MinimumElongation { get; set; }

    [Category("Measurement")]
    [Description("The distance between the filter and the tracker above which the filter starts again, as when the tracker revives a track elsewhere.")]
    public double ResetDistance { get; set; }

    [Category("Heading")]
    [Description("The speed above which the direction of motion tells the head from the tail, in units per second.")]
    public double HeadingSpeed { get; set; }

    [Category("Heading")]
    [Description("The standard deviation of the direction of motion as a measure of the body axis at HeadingSpeed, in radians; it falls as the speed grows.")]
    public double HeadingNoise { get; set; }

    [Category("Heading")]
    [Description("The distance an animal must move backwards above HeadingSpeed before its head and tail swap, so that a short step back keeps them.")]
    public double FlipDistance { get; set; }

    [Category("Heading")]
    [Description("The frame rate used to time steps when the tracks carry no timestamp.")]
    public double FrameRate { get; set; }

    // Each camera's view carries its own centre, so a disabled camera can't shift the others' centres. One
    // overload per number of cameras, so a Zip of any of them connects: Bonsai's Zip gives a Tuple for two
    // to seven inputs and a list from eight.
    public IObservable<IdentityTrackCollection> Process(IObservable<Tuple<IdentityTrackCollection, CameraView>> source)
    {
        return Process(source.Select(input => Tuple.Create(input.Item1, (IList<CameraView>)new[] { input.Item2 })));
    }

    public IObservable<IdentityTrackCollection> Process(IObservable<Tuple<IdentityTrackCollection, Tuple<CameraView, CameraView>>> source)
    {
        return Process(source.Select(input => Tuple.Create(input.Item1, (IList<CameraView>)new[] { input.Item2.Item1, input.Item2.Item2 })));
    }

    public IObservable<IdentityTrackCollection> Process(IObservable<Tuple<IdentityTrackCollection, Tuple<CameraView, CameraView, CameraView>>> source)
    {
        return Process(source.Select(input => Tuple.Create(input.Item1, (IList<CameraView>)new[] { input.Item2.Item1, input.Item2.Item2, input.Item2.Item3 })));
    }

    public IObservable<IdentityTrackCollection> Process(IObservable<Tuple<IdentityTrackCollection, Tuple<CameraView, CameraView, CameraView, CameraView>>> source)
    {
        return Process(source.Select(input => Tuple.Create(input.Item1, (IList<CameraView>)new[] { input.Item2.Item1, input.Item2.Item2, input.Item2.Item3, input.Item2.Item4 })));
    }

    public IObservable<IdentityTrackCollection> Process(IObservable<Tuple<IdentityTrackCollection, Tuple<CameraView, CameraView, CameraView, CameraView, CameraView>>> source)
    {
        return Process(source.Select(input => Tuple.Create(input.Item1, (IList<CameraView>)new[] { input.Item2.Item1, input.Item2.Item2, input.Item2.Item3, input.Item2.Item4, input.Item2.Item5 })));
    }

    public IObservable<IdentityTrackCollection> Process(IObservable<Tuple<IdentityTrackCollection, Tuple<CameraView, CameraView, CameraView, CameraView, CameraView, CameraView>>> source)
    {
        return Process(source.Select(input => Tuple.Create(input.Item1, (IList<CameraView>)new[] { input.Item2.Item1, input.Item2.Item2, input.Item2.Item3, input.Item2.Item4, input.Item2.Item5, input.Item2.Item6 })));
    }

    public IObservable<IdentityTrackCollection> Process(IObservable<Tuple<IdentityTrackCollection, Tuple<CameraView, CameraView, CameraView, CameraView, CameraView, CameraView, CameraView>>> source)
    {
        return Process(source.Select(input => Tuple.Create(input.Item1, (IList<CameraView>)new[] { input.Item2.Item1, input.Item2.Item2, input.Item2.Item3, input.Item2.Item4, input.Item2.Item5, input.Item2.Item6, input.Item2.Item7 })));
    }

    public IObservable<IdentityTrackCollection> Process(IObservable<Tuple<IdentityTrackCollection, IList<CameraView>>> source)
    {
        return Observable.Defer(() =>
        {
            var state = new PoseState();
            return source.Select(input => state.Step(this, input.Item1, input.Item2));
        });
    }

    // A blob of one camera on the plane of the contours: its centroid and the two ends of its major axis.
    class Blob
    {
        public double X;
        public double Y;
        public double X1;
        public double Y1;
        public double X2;
        public double Y2;
        public double Axis;
        public double HalfLength;
        public double Elongation;
        public bool Elongated;
    }

    class Sighting
    {
        public CameraCentre Centre;
        public Blob Blob;
    }

    static List<Blob> Blobs(Contours contours, double minimumElongation)
    {
        var blobs = new List<Blob>();
        if (contours == null) return blobs;
        for (var contour = contours.FirstContour; contour != null; contour = contour.HNext)
        {
            var points = contour.ToArray<Point>();
            if (points.Length < 3) continue;
            var component = ConnectedComponent.FromContour(contour);
            if (!(component.Area > 0) || float.IsNaN(component.Centroid.X)) continue;

            // The ends are where the contour reaches furthest along the major axis, taken on the axis itself.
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
            blobs.Add(new Blob
            {
                X = cx,
                Y = cy,
                X1 = cx + max * ux,
                Y1 = cy + max * uy,
                X2 = cx + min * ux,
                Y2 = cy + min * uy,
                Axis = component.Orientation,
                HalfLength = 0.5 * (max - min),
                Elongation = elongation,
                Elongated = elongation >= minimumElongation
            });
        }
        return blobs;
    }

    class PoseState
    {
        readonly Dictionary<int, PoseFilter> filters = new Dictionary<int, PoseFilter>();
        int epoch = int.MinValue;
        double lastTime = double.NaN;

        public IdentityTrackCollection Step(TrackHeadTail owner, IdentityTrackCollection tracks, IList<CameraView> cameras)
        {
            if (tracks.Epoch != epoch)
            {
                filters.Clear();
                epoch = tracks.Epoch;
                lastTime = double.NaN;
            }
            var time = tracks.Timestamp;
            var dt = !double.IsNaN(time) && !double.IsNaN(lastTime) ? Math.Max(time - lastTime, 0.0) : 1.0 / Math.Max(owner.FrameRate, 1e-6);
            if (!double.IsNaN(time)) lastTime = time;

            var output = new IdentityTrackCollection { Timestamp = tracks.Timestamp, FrameId = tracks.FrameId, Epoch = tracks.Epoch };
            foreach (var track in tracks)
            {
                // A pose the tracker itself gave is dropped, so that what comes out is this filter's or none.
                var copy = track.Copy();
                copy.HeadX = copy.HeadY = copy.TailX = copy.TailY = double.NaN;
                copy.HeadVelocityX = copy.HeadVelocityY = copy.TailVelocityX = copy.TailVelocityY = double.NaN;
                copy.Heading = copy.AngularVelocity = copy.BodyLength = copy.Height = copy.HeightUncertainty = double.NaN;
                output.Add(copy);
            }

            // Filters move on to this step; one far from its track has followed another animal and starts again.
            var present = new HashSet<int>();
            var active = new List<IdentityTrack>();
            foreach (var track in output)
            {
                if (track.TrackId < 0 || double.IsNaN(track.X)) continue;
                present.Add(track.TrackId);
                PoseFilter filter;
                if (filters.TryGetValue(track.TrackId, out filter))
                {
                    filter.Predict(owner, dt);
                    if (filter.DistanceTo(track.X, track.Y) > owner.ResetDistance) filters.Remove(track.TrackId);
                    else if (track.State == TrackState.Lost) filter.Stop();
                }
                if (track.State != TrackState.Lost) active.Add(track);
            }
            foreach (var id in filters.Keys.Where(id => !present.Contains(id)).ToList()) filters.Remove(id);

            var sightings = Associate(owner, active, cameras);
            foreach (var track in active)
            {
                List<Sighting> seen;
                sightings.TryGetValue(track.TrackId, out seen);
                PoseFilter filter;
                if (!filters.TryGetValue(track.TrackId, out filter))
                {
                    // A pose starts from the first step a camera sees the animal on its own.
                    if (seen == null) continue;
                    filter = new PoseFilter();
                    filter.Initialize(owner, track, seen);
                    filters.Add(track.TrackId, filter);
                    continue;
                }

                var updated = seen != null && filter.Update(owner, seen);
                if (!updated) filter.Anchor(owner, track);
                filter.Orient(owner, dt);
                filter.Constrain(owner);
            }

            foreach (var track in output)
            {
                PoseFilter filter;
                if (track.TrackId >= 0 && filters.TryGetValue(track.TrackId, out filter)) filter.Write(track);
            }
            return output;
        }

        // The blob each camera sees of each track that is not merged: the nearest to its predicted centroid,
        // unless another track is nearest to the same blob, as when this camera sees two animals as one.
        Dictionary<int, List<Sighting>> Associate(TrackHeadTail owner, List<IdentityTrack> active, IList<CameraView> cameras)
        {
            var sightings = new Dictionary<int, List<Sighting>>();
            foreach (var camera in cameras)
            {
                if (camera == null) continue;
                var blobs = Blobs(camera.Contours, owner.MinimumElongation);
                if (blobs.Count == 0) continue;
                var centre = camera.Centre;
                var nearest = new int[active.Count];
                var claims = new int[blobs.Count];
                for (int i = 0; i < active.Count; i++)
                {
                    nearest[i] = -1;
                    if (active[i].State == TrackState.Merged) continue;
                    double px, py;
                    PoseFilter filter;
                    if (filters.TryGetValue(active[i].TrackId, out filter)) filter.ProjectCentroid(owner, centre, out px, out py);
                    else
                    {
                        px = active[i].X;
                        py = active[i].Y;
                    }

                    var best = owner.AssociationDistance;
                    for (int b = 0; b < blobs.Count; b++)
                    {
                        var d = Math.Sqrt((blobs[b].X - px) * (blobs[b].X - px) + (blobs[b].Y - py) * (blobs[b].Y - py));
                        if (d < best)
                        {
                            best = d;
                            nearest[i] = b;
                        }
                    }
                    if (nearest[i] >= 0) claims[nearest[i]]++;
                }

                for (int i = 0; i < active.Count; i++)
                {
                    if (nearest[i] < 0 || claims[nearest[i]] > 1) continue;
                    List<Sighting> seen;
                    if (!sightings.TryGetValue(active[i].TrackId, out seen))
                    {
                        seen = new List<Sighting>();
                        sightings.Add(active[i].TrackId, seen);
                    }
                    seen.Add(new Sighting { Centre = centre, Blob = blobs[nearest[i]] });
                }
            }
            return sightings;
        }
    }

    class PoseFilter
    {
        const int X = 0, Y = 1, VX = 2, VY = 3, T = 4, W = 5, L = 6, D = 7, Z = 8, N = 9;

        // The squared Mahalanobis distances within which the centroid alone (two degrees of freedom) or the
        // centroid and both ends (six) are accepted, at a probability of 0.999.
        const double CentroidGate = 13.82;
        const double EndsGate = 22.46;

        // How far, in radians, the cameras' axis may lie from the filter's before the filter jumps to it; how
        // far one camera's may lie before its ends no longer count; how closely the cameras must agree on the
        // axis, as the length of the mean of their doubled axis angles; and the range of blob half-lengths, as
        // multiples of the body's, whose ends count, since a shorter blob is cut off or curled.
        const double RelockAngle = 0.52;
        const double EndsAngle = 0.79;
        const double Agreement = 0.8;
        const double ShortestBlob = 0.6;
        const double LongestBlob = 1.6;

        double[] s = new double[N];
        double[,] p = new double[N, N];
        double backward; // distance moved backwards above HeadingSpeed since the animal last moved forwards

        public void Initialize(TrackHeadTail owner, IdentityTrack track, List<Sighting> seen)
        {
            var height = Clamp(owner.InitialHeight, 0, owner.MaximumHeight);
            double x = 0, y = 0;
            foreach (var sighting in seen)
            {
                double gx, gy;
                Unproject(sighting.Centre, owner.ProjectionHeight, height, sighting.Blob.X, sighting.Blob.Y, out gx, out gy);
                x += gx;
                y += gy;
            }
            s = new double[N];
            s[X] = x / seen.Count;
            s[Y] = y / seen.Count;
            s[VX] = double.IsNaN(track.VelocityX) ? 0 : track.VelocityX;
            s[VY] = double.IsNaN(track.VelocityY) ? 0 : track.VelocityY;

            // The axis of the most elongated blob, pointing the way the animal moves when it moves fast enough.
            var longest = seen.Select(sighting => sighting.Blob).OrderByDescending(blob => blob.Elongation).First();
            var axis = longest.Axis;
            var speed = Math.Sqrt(s[VX] * s[VX] + s[VY] * s[VY]);
            if (speed > owner.HeadingSpeed && Math.Cos(Math.Atan2(s[VY], s[VX]) - axis) < 0) axis += Math.PI;
            s[T] = Wrap(axis);
            s[L] = Math.Max(longest.HalfLength, 5.0);
            s[Z] = height;

            p = new double[N, N];
            p[X, X] = p[Y, Y] = 30.0 * 30.0;
            p[VX, VX] = p[VY, VY] = 200.0 * 200.0;
            p[T, T] = 0.5 * 0.5;
            p[W, W] = 3.0 * 3.0;
            p[L, L] = 10.0 * 10.0;
            p[D, D] = 10.0 * 10.0;
            p[Z, Z] = Math.Max(height, 10.0) * Math.Max(height, 10.0);
            backward = 0;
        }

        public void Predict(TrackHeadTail owner, double dt)
        {
            if (dt <= 0) return;
            s[X] += s[VX] * dt;
            s[Y] += s[VY] * dt;
            s[T] = Wrap(s[T] + s[W] * dt);

            var f = Identity(N);
            f[X, VX] = dt;
            f[Y, VY] = dt;
            f[T, W] = dt;
            p = Multiply(Multiply(f, p), Transpose(f));
            AddWhiteAcceleration(X, VX, owner.AccelerationNoise, dt);
            AddWhiteAcceleration(Y, VY, owner.AccelerationNoise, dt);
            AddWhiteAcceleration(T, W, owner.AngularAccelerationNoise, dt);
            p[L, L] += owner.LengthNoise * owner.LengthNoise * dt;
            p[D, D] += owner.AsymmetryNoise * owner.AsymmetryNoise * dt;
            p[Z, Z] += owner.HeightNoise * owner.HeightNoise * dt;
        }

        void AddWhiteAcceleration(int position, int velocity, double noise, double dt)
        {
            var q = noise * noise;
            p[position, position] += q * dt * dt * dt / 3;
            p[position, velocity] += q * dt * dt / 2;
            p[velocity, position] += q * dt * dt / 2;
            p[velocity, velocity] += q * dt;
        }

        // A lost track stands still, as the tracker keeps it.
        public void Stop()
        {
            s[VX] = s[VY] = s[W] = 0;
        }

        public double DistanceTo(double x, double y)
        {
            return Math.Sqrt((s[X] - x) * (s[X] - x) + (s[Y] - y) * (s[Y] - y));
        }

        public void ProjectCentroid(TrackHeadTail owner, CameraCentre centre, out double x, out double y)
        {
            double[] m;
            double[,] h;
            Measure(centre, owner.ProjectionHeight, false, out m, out h);
            x = m[0];
            y = m[1];
        }

        // The centroid and, with ends, the front and rear ends as the camera projects them onto the plane of
        // the contours, and their Jacobian. A point at height z over the floor point g projects to
        // n + (g - n)(H - h0)/(H - z), with n the floor point under the camera, H its height and h0 the plane's.
        void Measure(CameraCentre centre, double planeHeight, bool ends, out double[] m, out double[,] h)
        {
            var rows = ends ? 6 : 2;
            m = new double[rows];
            h = new double[rows, N];
            double k = 1, kz = 0, nx = 0, ny = 0;
            if (centre != null && centre.Height > s[Z] + 1)
            {
                k = (centre.Height - planeHeight) / (centre.Height - s[Z]);
                kz = k / (centre.Height - s[Z]);
                nx = centre.X;
                ny = centre.Y;
            }

            ProjectPoint(m, h, 0, s[X], s[Y], k, kz, nx, ny);
            if (!ends) return;
            double ux = Math.Cos(s[T]), uy = Math.Sin(s[T]);
            double front = s[L] + s[D], rear = s[L] - s[D];
            ProjectPoint(m, h, 2, s[X] + front * ux, s[Y] + front * uy, k, kz, nx, ny);
            h[2, T] = -k * front * uy;
            h[3, T] = k * front * ux;
            h[2, L] = h[2, D] = k * ux;
            h[3, L] = h[3, D] = k * uy;
            ProjectPoint(m, h, 4, s[X] - rear * ux, s[Y] - rear * uy, k, kz, nx, ny);
            h[4, T] = k * rear * uy;
            h[5, T] = -k * rear * ux;
            h[4, L] = -k * ux;
            h[5, L] = -k * uy;
            h[4, D] = k * ux;
            h[5, D] = k * uy;
        }

        static void ProjectPoint(double[] m, double[,] h, int row, double gx, double gy, double k, double kz, double nx, double ny)
        {
            m[row] = nx + (gx - nx) * k;
            m[row + 1] = ny + (gy - ny) * k;
            h[row, X] = k;
            h[row + 1, Y] = k;
            h[row, Z] = (gx - nx) * kz;
            h[row + 1, Z] = (gy - ny) * kz;
        }

        static void Unproject(CameraCentre centre, double planeHeight, double height, double x, double y, out double gx, out double gy)
        {
            gx = x;
            gy = y;
            if (centre == null || centre.Height <= height + 1) return;
            var k = (centre.Height - planeHeight) / (centre.Height - height);
            gx = centre.X + (x - centre.X) / k;
            gy = centre.Y + (y - centre.Y) / k;
        }

        // Updates with the blobs the cameras see of the animal. Returns false when none fits.
        public bool Update(TrackHeadTail owner, List<Sighting> seen)
        {
            // A blob's axis is the body axis up to its sign, as a projection through the camera centre keeps
            // directions, when the blob is elongated and about as long as the body.
            var axial = seen.Where(sighting => sighting.Blob.Elongated &&
                sighting.Blob.HalfLength >= ShortestBlob * s[L] && sighting.Blob.HalfLength <= LongestBlob * s[L]).ToList();

            // A filter that falls behind a fast turn jumps to the axis the cameras agree on, on the side nearest
            // its own, before their ends stop fitting and it drifts past a right angle into the wrong order.
            double sx = 0, sy = 0, weight = 0;
            foreach (var sighting in axial)
            {
                var w = sighting.Blob.Elongation - 1;
                sx += w * Math.Cos(2 * sighting.Blob.Axis);
                sy += w * Math.Sin(2 * sighting.Blob.Axis);
                weight += w;
            }
            if (weight > 0 && Math.Sqrt(sx * sx + sy * sy) >= Agreement * weight)
            {
                var lag = WrapHalf(0.5 * Math.Atan2(sy, sx) - s[T]);
                if (Math.Abs(lag) > RelockAngle)
                {
                    s[T] = Wrap(s[T] + lag);
                    p[T, T] = Math.Max(p[T, T], lag * lag);
                }
            }

            var updated = false;
            foreach (var sighting in seen)
            {
                var ends = axial.Contains(sighting) && Math.Abs(WrapHalf(sighting.Blob.Axis - s[T])) <= EndsAngle;
                updated |= Update(owner, sighting.Centre, sighting.Blob, ends);
            }
            return updated;
        }

        // Updates with one camera's blob: the centroid and, with ends, both ends in the order nearest the
        // prediction, or the centroid alone when the ends do not fit. Returns false when nothing fits.
        bool Update(TrackHeadTail owner, CameraCentre centre, Blob blob, bool ends)
        {
            double[] m;
            double[,] h;
            double[,] inverse;
            if (ends)
            {
                Measure(centre, owner.ProjectionHeight, true, out m, out h);
                var c = owner.CentroidNoise * owner.CentroidNoise;
                var e = owner.EndNoise * owner.EndNoise;
                var r = Diagonal(c, c, e, e, e, e);
                var forward = new[] { blob.X - m[0], blob.Y - m[1], blob.X1 - m[2], blob.Y1 - m[3], blob.X2 - m[4], blob.Y2 - m[5] };
                var reversed = new[] { blob.X - m[0], blob.Y - m[1], blob.X2 - m[2], blob.Y2 - m[3], blob.X1 - m[4], blob.Y1 - m[5] };
                var distanceForward = Distance(forward, h, r, out inverse);
                var distanceReversed = Quadratic(reversed, inverse);
                var residual = distanceForward <= distanceReversed ? forward : reversed;
                if (Math.Min(distanceForward, distanceReversed) <= EndsGate)
                {
                    Apply(residual, h, r, inverse);
                    return true;
                }
            }

            Measure(centre, owner.ProjectionHeight, false, out m, out h);
            var noise = owner.CentroidNoise * owner.CentroidNoise;
            var centroidNoise = Diagonal(noise, noise);
            var centroid = new[] { blob.X - m[0], blob.Y - m[1] };
            if (Distance(centroid, h, centroidNoise, out inverse) > CentroidGate) return false;
            Apply(centroid, h, centroidNoise, inverse);
            return true;
        }

        // The tracker's own position, for a step when no camera sees the animal on its own.
        public void Anchor(TrackHeadTail owner, IdentityTrack track)
        {
            var variance = owner.AnchorNoise * owner.AnchorNoise;
            if (!double.IsNaN(track.PositionUncertainty)) variance += track.PositionUncertainty * track.PositionUncertainty;
            var h = new double[2, N];
            h[0, X] = 1;
            h[1, Y] = 1;
            var r = Diagonal(variance, variance);
            var residual = new[] { track.X - s[X], track.Y - s[Y] };
            double[,] inverse;
            Distance(residual, h, r, out inverse);
            Apply(residual, h, r, inverse);
        }

        // Above HeadingSpeed the body axis points the way the animal moves: it is pulled towards the direction
        // of motion, or turned round when the animal has moved backwards over FlipDistance.
        public void Orient(TrackHeadTail owner, double dt)
        {
            var speed = Math.Sqrt(s[VX] * s[VX] + s[VY] * s[VY]);
            if (owner.HeadingSpeed <= 0 || speed <= owner.HeadingSpeed) return;

            var difference = Wrap(Math.Atan2(s[VY], s[VX]) - s[T]);
            if (Math.Abs(difference) > Math.PI / 2)
            {
                backward += speed * dt;
                if (backward >= owner.FlipDistance)
                {
                    Flip();
                    backward = 0;
                }
                return;
            }

            backward = 0;
            var noise = owner.HeadingNoise * owner.HeadingSpeed / speed;
            var h = new double[1, N];
            h[0, T] = 1;
            var r = Diagonal(noise * noise);
            var residual = new[] { difference };
            double[,] inverse;
            Distance(residual, h, r, out inverse);
            Apply(residual, h, r, inverse);
        }

        // Head and tail swap: the axis turns round, and the ends' offset ahead of the centroid changes sign.
        void Flip()
        {
            s[T] = Wrap(s[T] + Math.PI);
            s[D] = -s[D];
            for (int i = 0; i < N; i++)
            {
                if (i == D) continue;
                p[i, D] = -p[i, D];
                p[D, i] = -p[D, i];
            }
        }

        public void Constrain(TrackHeadTail owner)
        {
            s[Z] = Clamp(s[Z], 0, Math.Max(owner.MaximumHeight, 0));
            s[L] = Clamp(s[L], 5.0, 200.0);
            s[D] = Clamp(s[D], -0.5 * s[L], 0.5 * s[L]);
        }

        public void Write(IdentityTrack track)
        {
            double ux = Math.Cos(s[T]), uy = Math.Sin(s[T]);
            double front = s[L] + s[D], rear = s[L] - s[D];
            track.X = s[X];
            track.Y = s[Y];
            track.VelocityX = s[VX];
            track.VelocityY = s[VY];
            track.PositionUncertainty = Math.Sqrt(0.5 * (p[X, X] + p[Y, Y]));
            track.HeadX = s[X] + front * ux;
            track.HeadY = s[Y] + front * uy;
            track.TailX = s[X] - rear * ux;
            track.TailY = s[Y] - rear * uy;
            track.HeadVelocityX = s[VX] - front * s[W] * uy;
            track.HeadVelocityY = s[VY] + front * s[W] * ux;
            track.TailVelocityX = s[VX] + rear * s[W] * uy;
            track.TailVelocityY = s[VY] - rear * s[W] * ux;
            track.Heading = Wrap(-s[T]);
            track.AngularVelocity = -s[W];
            track.BodyLength = front + rear;
            track.Height = s[Z];
            track.HeightUncertainty = Math.Sqrt(Math.Max(p[Z, Z], 0));
        }

        double Distance(double[] residual, double[,] h, double[,] r, out double[,] inverse)
        {
            inverse = Inverse(Add(Multiply(Multiply(h, p), Transpose(h)), r));
            return Quadratic(residual, inverse);
        }

        // The Kalman update in Joseph form, which keeps the covariance symmetric and positive.
        void Apply(double[] residual, double[,] h, double[,] r, double[,] inverse)
        {
            var gain = Multiply(Multiply(p, Transpose(h)), inverse);
            for (int i = 0; i < N; i++)
            {
                for (int j = 0; j < residual.Length; j++) s[i] += gain[i, j] * residual[j];
            }
            s[T] = Wrap(s[T]);
            var factor = Identity(N);
            var kh = Multiply(gain, h);
            for (int i = 0; i < N; i++)
            {
                for (int j = 0; j < N; j++) factor[i, j] -= kh[i, j];
            }
            p = Add(Multiply(Multiply(factor, p), Transpose(factor)), Multiply(Multiply(gain, r), Transpose(gain)));
        }
    }

    static double Wrap(double angle)
    {
        angle = Math.IEEERemainder(angle, 2 * Math.PI);
        return angle <= -Math.PI ? angle + 2 * Math.PI : angle;
    }

    // An angle between axes, which have no sign, in (-pi/2, pi/2].
    static double WrapHalf(double angle)
    {
        angle = Math.IEEERemainder(angle, Math.PI);
        return angle <= -Math.PI / 2 ? angle + Math.PI : angle;
    }

    static double Clamp(double value, double min, double max)
    {
        return Math.Max(min, Math.Min(max, value));
    }

    static double[,] Identity(int n)
    {
        var result = new double[n, n];
        for (int i = 0; i < n; i++) result[i, i] = 1;
        return result;
    }

    static double[,] Diagonal(params double[] values)
    {
        var result = new double[values.Length, values.Length];
        for (int i = 0; i < values.Length; i++) result[i, i] = values[i];
        return result;
    }

    static double[,] Transpose(double[,] a)
    {
        var result = new double[a.GetLength(1), a.GetLength(0)];
        for (int i = 0; i < a.GetLength(0); i++)
        {
            for (int j = 0; j < a.GetLength(1); j++) result[j, i] = a[i, j];
        }
        return result;
    }

    static double[,] Multiply(double[,] a, double[,] b)
    {
        int rows = a.GetLength(0), inner = a.GetLength(1), columns = b.GetLength(1);
        var result = new double[rows, columns];
        for (int i = 0; i < rows; i++)
        {
            for (int k = 0; k < inner; k++)
            {
                var value = a[i, k];
                if (value == 0) continue;
                for (int j = 0; j < columns; j++) result[i, j] += value * b[k, j];
            }
        }
        return result;
    }

    static double[,] Add(double[,] a, double[,] b)
    {
        var result = new double[a.GetLength(0), a.GetLength(1)];
        for (int i = 0; i < a.GetLength(0); i++)
        {
            for (int j = 0; j < a.GetLength(1); j++) result[i, j] = a[i, j] + b[i, j];
        }
        return result;
    }

    static double Quadratic(double[] v, double[,] m)
    {
        var result = 0.0;
        for (int i = 0; i < v.Length; i++)
        {
            for (int j = 0; j < v.Length; j++) result += v[i] * m[i, j] * v[j];
        }
        return result;
    }

    // Gauss-Jordan elimination with partial pivoting, for the small innovation covariances.
    static double[,] Inverse(double[,] a)
    {
        var n = a.GetLength(0);
        var m = (double[,])a.Clone();
        var result = Identity(n);
        for (int column = 0; column < n; column++)
        {
            var pivot = column;
            for (int row = column + 1; row < n; row++)
            {
                if (Math.Abs(m[row, column]) > Math.Abs(m[pivot, column])) pivot = row;
            }
            if (Math.Abs(m[pivot, column]) < 1e-12) throw new InvalidOperationException("The innovation covariance is singular.");
            if (pivot != column)
            {
                for (int j = 0; j < n; j++)
                {
                    var t = m[column, j]; m[column, j] = m[pivot, j]; m[pivot, j] = t;
                    t = result[column, j]; result[column, j] = result[pivot, j]; result[pivot, j] = t;
                }
            }
            var scale = 1.0 / m[column, column];
            for (int j = 0; j < n; j++)
            {
                m[column, j] *= scale;
                result[column, j] *= scale;
            }
            for (int row = 0; row < n; row++)
            {
                if (row == column) continue;
                var factor = m[row, column];
                if (factor == 0) continue;
                for (int j = 0; j < n; j++)
                {
                    m[row, j] -= factor * m[column, j];
                    result[row, j] -= factor * result[column, j];
                }
            }
        }
        return result;
    }
}
