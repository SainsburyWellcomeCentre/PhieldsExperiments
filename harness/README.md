# Tracking test harness

Runs the tracker on stored observations with chosen parameters, keeps every run with a record of what produced
it, scores it, and builds a page that compares runs.

Detection (images to blobs) is slow and is done once per dataset. Tracking reads the stored blobs, so a run
takes a few seconds.

## Run it

Once on each computer, copy `harness.example.json` to `harness.json` and set the results folder and the package
repository in it. `harness.json` is not kept in the repository.

```powershell
cd harness
.\harness.ps1 run                    # every row of experiments.csv
.\harness.ps1 run --only velocity*   # the rows whose name matches
.\harness.ps1 report                 # rebuild index.csv and report.html from the stored runs
```

Results go to the folder named as `root` in `harness.json`:

| Path | What it holds |
| --- | --- |
| `datasets\<name>\` | `dataset.json`, one `observations_cam<index>.csv` per camera, and `truth.csv` when the truth is known |
| `runs\<time>_<name>\` | `run.json`, `tracks.csv`, `updates.csv`, `frames.csv`, `scores.json` |
| `index.csv` | one row per run: its properties and every score |
| `report.html` | the runs of each dataset side by side |

## Files in this folder

| File | Purpose |
| --- | --- |
| `harness.example.json` | The settings to copy to `harness.json`: where Bonsai, the results folder and the package repository are on this computer. |
| `experiments.csv` | The experiment table: one row per run. `Name`, `Dataset` and `Workflow` are required; every other column is a property of the workflow. An empty cell leaves the property as the workflow has it. |
| `TrackAnimals.bonsai` | The tracking workflow: `ReadObservations` → `TrackAnimals` → `WriteTracks`. Its defaults are the values of `VideoTilingMultiAnimal3`. |
| `harness.ps1` | Starts the harness program, which lives in the package repository under `tools\TrackingHarness`. |
| `camera_quality.py` | One line per camera, with no tracker involved: how far it places a mouse from the other cameras, the noise of a still mouse, the share of blobs the network rejects, the apparent size of a mouse and, with `--recording`, `--chunk` and `--ffmpeg`, the edge blur of its video. Use a dataset detected with `RejectClass=-1`. Writes `camera_quality.csv` in the dataset folder: `python camera_quality.py <dataset folder>`. |
| `camera_disagreement.py` | Measures how far apart two cameras place the same mouse in a dataset, and how much a correction fitted from the blobs would remove: `python camera_disagreement.py <dataset folder>`. |

## How a run works

For each row the harness starts Bonsai without the editor:

```
Bonsai.exe TrackAnimals.bonsai --no-editor -p:Observations=<dataset folder> -p:Output=<run folder> -p:<Property>=<Value> ...
```

- A workflow for the harness exposes `Observations`, `Output` and everything a run may vary as properties at
  its top level. The command line cannot reach a property inside an included workflow.
- `AnimalCount` is set from the dataset unless the table sets it.
- Bonsai returns 0 even when the workflow fails while running, so the harness also reads the error stream and
  checks that tracks were written. A property that does not exist, or a value it cannot take, does make
  Bonsai return an error.
- `run.json` stores the dataset, the workflow and its hash, every property, the commit of this repository and
  of the package repository with whether they had uncommitted changes, the package version and build, the
  start time, the duration and the outcome.

## Settings of the tracking workflow

Besides the settings `VideoTilingMultiAnimal3` has, `TrackAnimals.bonsai` exposes:

| Property | What it does | Default |
| --- | --- | --- |
| `Motion` | `ConstantVelocity` or `ConstantAcceleration`. | velocity |
| `ContactsFromTracks` | A blob with two or more followed tracks predicted inside it is a contact of those tracks, whatever its area, and each is corrected with its centre at a noise the size of the blob. | false |
| `ReviveWithinReach` | A lost track is only restarted on a blob it could have reached since it was lost. | false |
| `RecoverInFrame` | A followed track that no blob fits on a frame, and that is in no contact, takes the nearest free blob within `MaximumDistance` on that same frame. Off, it is lost for that frame and takes the blob on the next. | false |
| `JumpOnRecovery` | A track that takes a blob outside its gate moves onto it: its position uncertainty is widened by the distance first, so the jump is not taken for motion. It gave no gain once `RecoverInFrame` was on. | false |
| `ExplainedDistance` | An unmatched blob within this distance of a followed track that has no blob in that camera is not given to a lost track. | 0 (off) |
| `AnimalHeight` | Corrects each camera for the parallax of this height, when the dataset has the camera positions. | 0 (off) |
| `RejectClass`, `RejectScore` | Drops blobs by a class score of the network, at the tracking stage. | -1 (off) |
| `Cameras`, `Skip`, `Count` | The cameras and frames of the dataset to use. | all |

## Pose in the tracker's filter

With `Pose` the filter of each track also holds the body axis from tail to head, its turn rate, the body
length and the height of the centroid, and `tracks.csv` gains `HeadX`, `HeadY`, `TailX`, `TailY`, `BodyAxis`,
`TurnRate`, `BodyLength` and `BodyHeight`. Each update has a switch:

| Property | What it does | Default |
| --- | --- | --- |
| `Pose` | The filter holds the pose. Off, the tracker is as before. | false |
| `BodyEndUpdates` | The two ends of the blob of a camera that sees an animal on its own correct the axis and the length. They are measured from the centre of that blob, so they do not move the track. | true |
| `HeadingFromMotion` | Above `HeadingSpeed`, the direction of motion tells the head from the tail. | true |
| `EstimateHeight` | The height comes from the disagreement of the cameras. This does change where the tracks are. | false |

The ends of a blob are stored with it (`End1X`, `End1Y`, `End2X`, `End2Y`, `Elongation`) in datasets detected
since 2026-11-28. A dataset without them gives the ends of the long side of each box.

`pose_compare.py <first.csv> <second.csv>` compares two pose logs of the same run, as the `WritePoseLog` node
writes them. It was used to compare the filter with `TrackHeadTail`, which it replaces. `--csv <file>` also
writes the table to a file.

## Scores

Without truth: observations no track took, time lost, frames in which an animal has no track
(`frames_incomplete_fraction`), frames with two followed tracks within 20 mm of each other
(`tracks_coincide_fraction`), lost tracks restarted elsewhere, tracks that took a blob outside their gate on the same frame (`recoveries`),
steps faster than an animal moves, the error of
the filter's prediction 1, 2, 5, 10, 20 and 40 frames ahead, the mean squared distance of the innovation (2
when the filter's noise values fit the data), and for each camera how far its blobs lie from the prediction
(`camera_<index>_residual_median`).

The rows of `experiments.csv` whose names start with `cmp-` run each approach on all cameras and on each
camera alone: `.\harness.ps1 run --only "cmp-*"`. The rows starting `recover-` compare `RecoverInFrame` and
`JumpOnRecovery`, on and off.

With the pose: how often the head leads when the animal moves fast (`pose_forward_fraction`), how often head
and tail swap (`pose_flips_per_minute`), and the body length and height.

With truth: tracks that jump to another animal with no contact, tracks that come out of a contact on the other
animal, animals with no track, the errors of position and velocity and, with the pose, how often the head is
at the right end and the error of the body axis.

The prediction scores compare with a measured blob centre, which has its own error, so they cannot reach zero.

## Datasets

A synthetic scene, with truth:

```powershell
.\harness.ps1 scene --name synthetic-4-contacts --animals 4 --duration 300 --seed 1 --social 0.08
```

The motion of a scene is invented. Scenes show that the harness and the tracker work and give scores against
truth; they do not say which motion model suits real mice.

A recording, without the rig:

```powershell
.\harness.ps1 detect --name 2026-11-12T11 `
    --workflow ..\workflows\Exp0\VideoTilingMultiAnimal3Replay.bonsai `
    --recording <recording folder> `
    --chunk 2026-11-12T11-00-00 --cameras "5=North,3=West,4=East" --animals 4
```

Since 2026-11-28 the replay workflow is saved with the reject rule off (`RejectClass` -1) and large blobs kept
(`KeepArea` 3000). Its tracker has `ReviveWithinReach`, `ContactsFromTracks`, `RecoverInFrame` and `Pose` on. To detect as `VideoTilingMultiAnimal3` does, add `--properties "RejectClass=4;KeepArea=0"`
to the command above.

This runs `VideoTilingMultiAnimal3Replay` on the videos and keeps the observations of each camera as the
dataset, with the position of each camera beside them (`viewpoint_cam<index>.csv`). `--properties
"RejectClass=-1;KeepArea=3000"` sets detection properties of the workflow for that dataset: `RejectClass` is
the class of the network that drops a blob (-1 drops none, and the tracking workflow can then apply the rule
itself), and `KeepArea` is the area in pixels from which a blob is kept whatever its shape. The 11-minute file takes about 15 minutes. `--offset` and `--duration`, in seconds, take a part of it.
The camera indices are the `CameraIndex` values of the `CameraPipeline3` nodes; list the cameras whose
observations the workflow writes.

## The replay workflow

`workflows\Exp0\VideoTilingMultiAnimal3Replay.bonsai` is `VideoTilingMultiAnimal3` without the Harp devices.
It has the same `ImageProcessing` group and camera panel. The camera controller, the clock synchroniser and
the triggered players are replaced by one node, `ReplayRecording`, in the `Players` group.

- **What it replays.** For each camera of the rig configuration it reads
  `<Recording>\<Camera>\<Camera>_<Chunk>.avi` and the frame log beside it. Frame n of the video is sent with
  the Harp timestamp, frame number and camera timestamp of row n of the log, as the live `FrameEvents` carry
  them. Frames go out in the order they were recorded, across cameras.
- **Speed.** It does not follow the clock. The `Observations` group reports the Harp time of the last frame
  every camera has finished, and the replay stays at most `Lookahead` (0.25 s of recording) ahead of that. So
  it runs as fast as the pipeline does, and no faster. Set `Speed` to 1 to watch at the recorded speed.
- **Start.** The replay starts when the `Observations` group has connected, which is after every camera
  pipeline has. The first frame of `FirstCamera` (Center) is sent two seconds ahead, because the side cameras
  need its output before they can process their own.
- **End.** The camera pipeline is built on `BehaviorSubject`, which never passes on the end of a sequence, so
  the workflow does not stop by itself. When the pipeline has taken the last frame, the replay writes
  `ReplayRecording: finished, …` to the standard output. The harness waits for that line and stops Bonsai.
- **Files.** The `Observations` group writes `observations_cam<index>.csv` for each camera to the folder given
  as `Output`, and writes nothing while `Output` is empty.
- **Properties at the top:** `Recording`, `Chunk`, `Offset`, `Duration`, `Speed`, `Output`.
- **South.** A camera that dropped frames keeps the right time on each of its frames here, because each frame
  takes its time from that camera's own log. South is still disabled, as in `VideoTilingMultiAnimal3`: the
  tracker in `ImageProcessing` joins the cameras by order, not by time, so South would still drift there.
- **A copy.** `ImageProcessing`, with the calibration of each camera, was copied from
  `VideoTilingMultiAnimal3` on 2026-11-27. A change made in one of the two workflows is not in the other.

A recording made by running `VideoTilingMultiAnimal3` itself on the rig can also be brought in, with
`WriteCameraObservations` nodes after `cam1` … `cam4` and `harness.ps1 import`, which puts back the recorded
time of every frame from the frame logs.
