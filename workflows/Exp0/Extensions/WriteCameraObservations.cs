using Bonsai;
using Bonsai.Harp;
using Bonsai.MultiAnimalTracking;
using OpenCV.Net;
using System;
using System.ComponentModel;
using System.Reactive.Linq;

/// <summary>
/// Represents an operator that writes the observations of one camera to a text file, with the time of each
/// frame, and passes its input on. Tracking can then be run again from the file, without the images.
/// </summary>
/// <remarks>
/// The file is the observation file of the package (ObservationLog), named observations_cam&lt;index&gt;.csv
/// after the camera. Each frame is written with its position in the sequence as frame number and the Harp time
/// of the camera frame as time. The position of the camera is written beside it, as viewpoint_cam&lt;index&gt;.csv.
/// Nothing is written while the folder is not set. The file is brought up to
/// date after every frame, because a camera's sequence in this workflow never ends and the file is read while
/// the workflow is still running.
/// </remarks>
[Combinator]
[Description("Writes the observations of one camera to a text file with the time of each frame, so tracking can be run again from the file. Nothing is written while the folder is not set.")]
[WorkflowElementCategory(ElementCategory.Sink)]
public class WriteCameraObservations
{
    [Description("The folder the file is written to, named observations_cam<index>.csv after the camera. Empty writes nothing.")]
    [Editor("Bonsai.Design.FolderNameEditor, Bonsai.Design", DesignTypes.UITypeEditor)]
    public string Path { get; set; }

    public IObservable<Timestamped<Tuple<IplImage, CameraView>>> Process(IObservable<Timestamped<Tuple<IplImage, CameraView>>> source)
    {
        return Write(source, input => input.Value.Item2.Observations, input => input.Seconds, input => input.Value.Item2.Centre);
    }

    public IObservable<Timestamped<CameraView>> Process(IObservable<Timestamped<CameraView>> source)
    {
        return Write(source, input => input.Value.Observations, input => input.Seconds, input => input.Value.Centre);
    }

    public IObservable<Timestamped<ViewObservationCollection>> Process(IObservable<Timestamped<ViewObservationCollection>> source)
    {
        return Write(source, input => input.Value, input => input.Seconds, input => null);
    }

    IObservable<TSource> Write<TSource>(IObservable<TSource> source, Func<TSource, ViewObservationCollection> observations, Func<TSource, double> seconds, Func<TSource, CameraCentre> centre)
    {
        return Observable.Defer(() =>
        {
            var folder = Path;
            if (string.IsNullOrEmpty(folder)) return source;

            ObservationLog.Writer writer = null;
            long index = 0;
            return source.Do(
                input =>
                {
                    var view = observations(input);
                    if (view == null) return;
                    if (writer == null)
                    {
                        // With the two ends of each blob, which the pose in the tracker's filter is corrected with.
                        writer = new ObservationLog.Writer(System.IO.Path.Combine(folder, ObservationLog.FileName(view.Camera)), true);

                        // The position of the camera goes beside the file, for the parallax of each camera.
                        var position = centre(input);
                        if (position != null)
                        {
                            ObservationLog.WriteViewpoint(folder, view.Camera, new CameraPosition(position.X, position.Y, position.Height));
                        }
                    }

                    // The collection goes on to the tracker as it is; the file gets a copy that carries the time.
                    var timed = new ViewObservationCollection(view.Camera);
                    timed.FrameId = index++;
                    timed.Timestamp = seconds(input);
                    foreach (var observation in view) timed.Add(observation);
                    writer.Write(timed);
                    writer.Flush();
                }).Finally(() =>
                {
                    if (writer != null) writer.Dispose();
                    writer = null;
                });
        });
    }
}
