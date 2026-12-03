using Bonsai;
using Bonsai.MultiAnimalTracking;
using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reactive.Linq;
using System.Text;

/// <summary>
/// Represents an operator that writes the pose of every track of every frame to a text file, one row per
/// track, so that two pose estimates of the same run can be compared. The tracks pass through unchanged.
/// </summary>
[Combinator]
[Description("Writes the position, head, tail, heading, body length and height of every track of every frame to a text file. Writes nothing while the path is empty.")]
[WorkflowElementCategory(ElementCategory.Sink)]
public class WritePoseLog
{
    public const string Header = "Frame,Seconds,Slot,Track,Identity,State,Group,X,Y,VelocityX,VelocityY,HeadX,HeadY,TailX,TailY,Heading,AngularVelocity,BodyLength,Height,HeightUncertainty";

    [Description("The path of the file to write. Empty writes nothing.")]
    [Editor("Bonsai.Design.SaveFileNameEditor, Bonsai.Design", DesignTypes.UITypeEditor)]
    public string Path { get; set; }

    public IObservable<IdentityTrackCollection> Process(IObservable<IdentityTrackCollection> source)
    {
        return Observable.Defer(() =>
        {
            var path = Path;
            if (string.IsNullOrEmpty(path)) return source;
            var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            var writer = new StreamWriter(path, false, new UTF8Encoding(false));
            writer.WriteLine(Header);
            var line = new StringBuilder();
            long count = 0;
            return source.Do(tracks =>
            {
                var frame = tracks.FrameId >= 0 ? tracks.FrameId : count;
                count++;
                for (int slot = 0; slot < tracks.Count; slot++)
                {
                    var t = tracks[slot];
                    line.Clear();
                    line.Append(frame.ToString(CultureInfo.InvariantCulture));
                    Add(line, tracks.Timestamp);
                    line.Append(',').Append(slot.ToString(CultureInfo.InvariantCulture));
                    line.Append(',').Append(t.TrackId.ToString(CultureInfo.InvariantCulture));
                    line.Append(',').Append(t.IdentityIndex.ToString(CultureInfo.InvariantCulture));
                    line.Append(',').Append(t.State.ToString());
                    line.Append(',').Append(t.GroupId.ToString(CultureInfo.InvariantCulture));
                    Add(line, t.X);
                    Add(line, t.Y);
                    Add(line, t.VelocityX);
                    Add(line, t.VelocityY);
                    Add(line, t.HeadX);
                    Add(line, t.HeadY);
                    Add(line, t.TailX);
                    Add(line, t.TailY);
                    Add(line, t.Heading);
                    Add(line, t.AngularVelocity);
                    Add(line, t.BodyLength);
                    Add(line, t.Height);
                    Add(line, t.HeightUncertainty);
                    writer.WriteLine(line.ToString());
                }
                // The file is read while the workflow still runs, which never ends by itself.
                writer.Flush();
            }).Finally(writer.Dispose);
        });
    }

    static void Add(StringBuilder line, double value)
    {
        line.Append(',').Append(double.IsNaN(value) ? "NaN" : value.ToString("R", CultureInfo.InvariantCulture));
    }
}
