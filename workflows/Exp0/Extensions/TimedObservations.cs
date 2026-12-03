using Bonsai;
using Bonsai.Harp;
using Bonsai.MultiAnimalTracking;
using OpenCV.Net;
using System;
using System.ComponentModel;
using System.Reactive.Linq;

/// <summary>
/// Represents an operator that takes the observations of a camera out of its timestamped view and gives
/// them the Harp time of the frame and the position of the camera, so that the tracker steps by the time
/// between frames and can correct for the parallax of each camera.
/// </summary>
/// <remarks>
/// The camera pipeline projects its detections without a time, so a tracker fed with the observations alone
/// has to assume a frame rate. The observations are copied; the view keeps its own collection as it was.
/// </remarks>
[Combinator]
[Description("Takes the observations of a camera out of its timestamped view, with the Harp time of the frame and the position of the camera.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class TimedObservations
{
    public IObservable<ViewObservationCollection> Process(IObservable<Timestamped<Tuple<IplImage, CameraView>>> source)
    {
        return Process(source.Select(input => Timestamped.Create(input.Value.Item2, input.Seconds)));
    }

    public IObservable<ViewObservationCollection> Process(IObservable<Timestamped<CameraView>> source)
    {
        return source.Select((input, index) =>
        {
            var view = input.Value;
            var observations = view.Observations;
            var timed = new ViewObservationCollection(observations.Camera);
            timed.FrameId = observations.FrameId >= 0 ? observations.FrameId : index;
            timed.Timestamp = input.Seconds;
            if (view.Centre != null) timed.Viewpoint = new CameraPosition(view.Centre.X, view.Centre.Y, view.Centre.Height);
            foreach (var observation in observations) timed.Add(observation);
            return timed;
        });
    }
}
