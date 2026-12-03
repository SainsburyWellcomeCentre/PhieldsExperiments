using Aeon.Video;
using Bonsai;
using Bonsai.Harp;
using OpenCV.Net;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Represents an operator that replays the cameras of a recording without the rig: every frame of every
/// video is emitted with the Harp timestamp, frame number and camera timestamp it was recorded with, in the
/// order the frames were taken, one sequence per camera.
/// </summary>
/// <remarks>
/// Each camera has a video and a frame log beside it, &lt;Path&gt;\&lt;Camera&gt;\&lt;Camera&gt;_&lt;Chunk&gt;.avi and .csv, and
/// frame n of the video is row n of the log. The output is what the FrameEvents of the live workflow carry:
/// one group per camera, with the key given for it, of Harp-timestamped video frames.
/// <para>
/// The replay does not follow the clock. With the second input connected, a sequence of the Harp times of
/// the frames that have left the pipeline, it sends frames as fast as the pipeline takes them and never
/// runs more than <see cref="Lookahead"/> seconds of recording ahead of it. It starts at the first value of
/// that sequence, which may be NaN to say only that the workflow is ready. Without the second input, or to
/// slow the replay down, set <see cref="Speed"/>.
/// </para>
/// When the last frame has been sent and the pipeline has taken it, the replay writes a line starting with
/// "ReplayRecording: finished," to the standard output and its sequences end.
/// <para>
/// Cameras that nothing in the workflow listens to are not read. A camera that lost frames while recording
/// has those frames missing from its video and its log alike, so its frames keep their own times.
/// </para>
/// </remarks>
[Combinator]
[Description("Replays the cameras of a recording from their videos and frame logs, each frame with the Harp timestamp it was recorded with, as fast as the pipeline takes them.")]
[WorkflowElementCategory(ElementCategory.Combinator)]
public class ReplayRecording
{
    public ReplayRecording()
    {
        Lookahead = 0.25;
        StartDelay = 2;
        Timeout = 60;
    }

    [Category("Recording")]
    [Description("The folder of the recording session, which holds one folder per camera.")]
    [Editor("Bonsai.Design.FolderNameEditor, Bonsai.Design", DesignTypes.UITypeEditor)]
    public string Path { get; set; }

    [Category("Recording")]
    [Description("The part of the file names after the camera name, as 2026-11-12T11-00-00 in West_2026-11-12T11-00-00.avi.")]
    public string Chunk { get; set; }

    [Category("Recording")]
    [Description("The time in seconds from the first frame of the recording at which the replay starts.")]
    public double Offset { get; set; }

    [Category("Recording")]
    [Description("The length in seconds of recording to replay. Zero replays to the end.")]
    public double Duration { get; set; }

    [Category("Pace")]
    [Description("The speed of the replay relative to the recording: 1 follows the recorded times, 2 is twice as fast. Zero sets no limit, and the replay goes as fast as the pipeline takes the frames.")]
    public double Speed { get; set; }

    [Category("Pace")]
    [Description("The most the replay may run ahead of the pipeline, in seconds of recording. It applies when the second input is connected.")]
    public double Lookahead { get; set; }

    [Category("Pace")]
    [Description("The time in seconds the replay waits for a frame to leave the pipeline before it sends the next one regardless. Zero waits without limit.")]
    public double Timeout { get; set; }

    [Category("Start")]
    [Description("The time in seconds the first camera's first frame is given before the others follow. Without the second input, also the time between the start of the workflow and the first frame, which must let every branch connect to its camera.")]
    public double StartDelay { get; set; }

    [Category("Start")]
    [Description("The name of a camera whose first frame is sent alone, ahead of the others by the start delay. Use it for the camera the others register on, so its output exists before theirs is needed.")]
    public string FirstCamera { get; set; }

    /// <summary>
    /// Replays the cameras named by the first item of each key, at the speed set.
    /// </summary>
    public IObservable<IGroupedObservable<Tuple<TName, TValue>, Timestamped<VideoDataFrame>>> Process<TName, TValue>(IObservable<Tuple<TName, TValue>> source)
    {
        return Replay(source, key => Convert.ToString(key.Item1, CultureInfo.InvariantCulture), null);
    }

    /// <summary>
    /// Replays the cameras named by the first item of each key, as fast as the pipeline takes the frames:
    /// the second sequence holds the Harp time of every frame that has left the pipeline.
    /// </summary>
    public IObservable<IGroupedObservable<Tuple<TName, TValue>, Timestamped<VideoDataFrame>>> Process<TName, TValue>(IObservable<Tuple<TName, TValue>> source, IObservable<double> processed)
    {
        return Replay(source, key => Convert.ToString(key.Item1, CultureInfo.InvariantCulture), processed);
    }

    /// <summary>
    /// The start of the line written to the standard output when the replay has ended.
    /// </summary>
    public const string FinishedMessage = "ReplayRecording: finished,";

    sealed class Camera<TKey> : IGroupedObservable<TKey, Timestamped<VideoDataFrame>>
    {
        public readonly Subject<Timestamped<VideoDataFrame>> Frames = new Subject<Timestamped<VideoDataFrame>>();
        public TKey CameraKey;
        public string Name;
        public string VideoFile;
        public double[] Seconds;
        public long[] FrameId;
        public long[] Timestamp;
        public int Next;
        public Capture Capture;

        public TKey Key
        {
            get { return CameraKey; }
        }

        public IDisposable Subscribe(IObserver<Timestamped<VideoDataFrame>> observer)
        {
            return Frames.Subscribe(observer);
        }
    }

    // What the pipeline has finished, shared between the replay and the sequence that reports it.
    sealed class Progress
    {
        public double Seconds = double.NaN;
        public long Count;
        public bool Started;
        public bool Completed;
    }

    Camera<TKey> Open<TKey>(TKey key, string name)
    {
        if (string.IsNullOrEmpty(Path)) throw new InvalidOperationException("The folder of the recording is not set.");
        if (string.IsNullOrEmpty(Chunk)) throw new InvalidOperationException("The chunk of the recording is not set.");
        var video = System.IO.Path.Combine(Path, name, name + "_" + Chunk + ".avi");
        var log = System.IO.Path.ChangeExtension(video, ".csv");
        if (!File.Exists(video)) throw new InvalidOperationException("The video '" + video + "' does not exist.");
        if (!File.Exists(log)) throw new InvalidOperationException("The frame log '" + log + "' does not exist.");

        var rows = File.ReadAllLines(log).Skip(1).Where(row => row.Length > 0).ToArray();
        var camera = new Camera<TKey>();
        camera.CameraKey = key;
        camera.Name = name;
        camera.VideoFile = video;
        camera.Seconds = new double[rows.Length];
        camera.FrameId = new long[rows.Length];
        camera.Timestamp = new long[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            var cells = rows[i].Split(',');
            if (cells.Length != 3 ||
                !double.TryParse(cells[0], NumberStyles.Float, CultureInfo.InvariantCulture, out camera.Seconds[i]) ||
                !long.TryParse(cells[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out camera.FrameId[i]) ||
                !long.TryParse(cells[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out camera.Timestamp[i]))
            {
                throw new InvalidOperationException("Row " + (i + 2) + " of the frame log '" + log + "' is not three numbers: seconds, frame number, camera timestamp.");
            }
        }
        return camera;
    }

    IObservable<IGroupedObservable<TKey, Timestamped<VideoDataFrame>>> Replay<TKey>(IObservable<TKey> source, Func<TKey, string> name, IObservable<double> processed)
    {
        return source.ToList().SelectMany(keys => Observable.Create<IGroupedObservable<TKey, Timestamped<VideoDataFrame>>>(observer =>
        {
            var cancellation = new CancellationTokenSource();
            var progress = new Progress();
            var subscription = Disposable.Empty;
            if (processed != null)
            {
                subscription = processed.Subscribe(
                    seconds =>
                    {
                        lock (progress)
                        {
                            // A value that is not a time only says that the branch reporting progress has connected.
                            progress.Started = true;
                            if (!double.IsNaN(seconds))
                            {
                                if (double.IsNaN(progress.Seconds) || seconds > progress.Seconds) progress.Seconds = seconds;
                                progress.Count++;
                            }
                            Monitor.PulseAll(progress);
                        }
                    },
                    error =>
                    {
                        lock (progress) { progress.Completed = true; Monitor.PulseAll(progress); }
                    },
                    () =>
                    {
                        lock (progress) { progress.Completed = true; Monitor.PulseAll(progress); }
                    });
            }

            var token = cancellation.Token;
            Task.Factory.StartNew(() =>
            {
                var cameras = new List<Camera<TKey>>();
                try
                {
                    foreach (var key in keys) cameras.Add(Open(key, name(key)));
                    foreach (var camera in cameras) observer.OnNext(camera);
                    if (cameras.Count > 0) Run(cameras, progress, processed != null, token);
                    if (token.IsCancellationRequested) return;
                    foreach (var camera in cameras) camera.Frames.OnCompleted();
                    observer.OnCompleted();
                }
                catch (Exception ex)
                {
                    if (!token.IsCancellationRequested) observer.OnError(ex);
                }
                finally
                {
                    foreach (var camera in cameras)
                    {
                        if (camera.Capture != null) camera.Capture.Dispose();
                    }
                }
            }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            return new CompositeDisposable(subscription, Disposable.Create(cancellation.Cancel));
        }));
    }

    static bool Wait(double seconds, CancellationToken token)
    {
        if (seconds > 0) token.WaitHandle.WaitOne(TimeSpan.FromSeconds(seconds));
        return !token.IsCancellationRequested;
    }

    void Run<TKey>(List<Camera<TKey>> cameras, Progress progress, bool paced, CancellationToken token)
    {
        // The replay starts once every branch of the workflow has connected to its camera. The branch that
        // reports progress comes after the pipeline, so its first value says so; without it, the start delay
        // has to be long enough. A camera with no listener by then is not read.
        if (paced)
        {
            var waited = Stopwatch.StartNew();
            lock (progress)
            {
                while (!progress.Started && !progress.Completed && (Timeout <= 0 || waited.Elapsed.TotalSeconds < Timeout))
                {
                    if (token.IsCancellationRequested) return;
                    Monitor.Wait(progress, 100);
                }
            }
        }
        else if (!Wait(StartDelay, token)) return;
        var active = cameras.Where(camera => camera.Frames.HasObservers && camera.Seconds.Length > 0).ToList();
        if (active.Count == 0) return;
        foreach (var camera in active)
        {
            camera.Capture = Capture.CreateFileCapture(camera.VideoFile);
            if (camera.Capture == null) throw new InvalidOperationException("The video '" + camera.VideoFile + "' could not be opened.");
        }

        var from = active.Min(camera => camera.Seconds[0]) + Math.Max(Offset, 0);
        var to = Duration > 0 ? from + Duration : double.PositiveInfinity;
        foreach (var camera in active)
        {
            while (camera.Next < camera.Seconds.Length && camera.Seconds[camera.Next] < from)
            {
                if (token.IsCancellationRequested) return;
                camera.Capture.GrabFrame();
                camera.Next++;
            }
        }

        var lead = FirstCamera;
        var first = true;
        var firstTime = double.NaN;
        var clock = new Stopwatch();
        var sent = 0;
        var lastTime = double.NaN;
        Console.WriteLine("ReplayRecording: replaying " + string.Join(", ", active.Select(camera => camera.Name).ToArray()) + ".");
        while (!token.IsCancellationRequested)
        {
            // The earliest frame not yet sent, across the cameras; of frames taken together, the lead camera's first.
            Camera<TKey> next = null;
            var time = double.PositiveInfinity;
            foreach (var camera in active)
            {
                if (camera.Next >= camera.Seconds.Length) continue;
                var seconds = camera.Seconds[camera.Next];
                if (seconds < time || (seconds == time && next != null && camera.Name == lead && next.Name != lead))
                {
                    next = camera;
                    time = seconds;
                }
            }
            if (next == null || time >= to) break;
            if (double.IsNaN(firstTime))
            {
                firstTime = time;
                clock.Start();
            }

            if (paced && !WaitForPipeline(progress, time, firstTime, token)) return;
            var speed = Speed;
            if (speed > 0 && !Wait((time - firstTime) / speed - clock.Elapsed.TotalSeconds, token)) return;

            var frame = next.Capture.QueryFrame();
            if (frame == null)
            {
                // The video is shorter than its log: the camera ends here.
                next.Next = next.Seconds.Length;
                continue;
            }

            // As the live cameras give it: one channel of 8 bits.
            IplImage image;
            if (frame.Channels == 1) image = frame.Clone();
            else
            {
                image = new IplImage(frame.Size, IplDepth.U8, 1);
                CV.CvtColor(frame, image, ColorConversion.Bgr2Gray);
            }

            var index = next.Next++;
            sent++;
            lastTime = time;
            next.Frames.OnNext(Timestamped.Create(new VideoDataFrame(image, next.FrameId[index], next.Timestamp[index]), next.Seconds[index]));
            if (first)
            {
                first = false;
                if (!string.IsNullOrEmpty(lead) && next.Name == lead && !Wait(StartDelay, token)) return;
            }
        }

        // The replay ends when the pipeline has taken the last frame. A pipeline built on subjects that never
        // end cannot say so itself, so a program that waits for the replay reads this line.
        if (token.IsCancellationRequested) return;
        if (paced && sent > 0 && !WaitForPipeline(progress, lastTime + Lookahead, firstTime, token)) return;
        Console.WriteLine(FinishedMessage + " " + sent + " frames in " + clock.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s.");
    }

    // Holds the replay until the pipeline is within the lookahead of the frame about to be sent.
    bool WaitForPipeline(Progress progress, double time, double firstTime, CancellationToken token)
    {
        var waited = Stopwatch.StartNew();
        lock (progress)
        {
            var count = progress.Count;
            while (!progress.Completed && time > (double.IsNaN(progress.Seconds) ? firstTime : progress.Seconds) + Lookahead)
            {
                if (token.IsCancellationRequested) return false;
                Monitor.Wait(progress, 100);
                if (progress.Count != count)
                {
                    count = progress.Count;
                    waited.Restart();
                }
                else if (Timeout > 0 && waited.Elapsed.TotalSeconds > Timeout)
                {
                    // Nothing has left the pipeline for too long: let this frame go and wait again at the next.
                    Console.WriteLine("ReplayRecording: no frame left the pipeline for " + Timeout.ToString(CultureInfo.InvariantCulture) + " s; the replay goes on.");
                    progress.Seconds = time - Lookahead;
                    break;
                }
            }
        }
        return !token.IsCancellationRequested;
    }
}
